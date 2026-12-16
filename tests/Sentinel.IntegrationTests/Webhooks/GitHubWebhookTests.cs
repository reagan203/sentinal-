using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Infrastructure.Realtime;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Webhooks;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class GitHubWebhookTests(PostgresFixture postgres)
{
    private const string Secret = "test-webhook-secret-0123456789";
    private const string FixBranch = "sentinel/fix-INC-1042";
    private const string MergeSha = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";
    private static readonly Dictionary<string, string?> Settings = new() { ["Sentinel:GitHub:WebhookSecret"] = Secret };

    [Fact]
    [Trait("Id", "PL-T35")]
    public async Task Post_BadOrMissingSignature_401AndNothingStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs, Settings);
        using var client = api.CreateClient();
        var body = Payload("workflow_run.completed.json");

        var missing = await client.SendAsync(Request(body, "d-1", signature: null), ct);
        var wrong = await client.SendAsync(Request(body, "d-2", signature: GitHubWebhookSignature.Sign("another-secret", Encoding.UTF8.GetBytes(body))), ct);
        var tampered = await client.SendAsync(Request(body.Replace("success", "failure"), "d-3", signature: Sign(body)), ct);

        missing.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        missing.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        tampered.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAsync(cs, """SELECT count(*) FROM "WebhookDeliveries" """, ct)).ShouldBe(0);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" """, ct)).ShouldBe(0);
        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" """, ct)).ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-T35")]
    public async Task Post_NoSecretConfigured_401()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateClient();
        var body = Payload("workflow_run.completed.json");

        var response = await client.SendAsync(Request(body, "d-1", Sign(body)), ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAsync(cs, """SELECT count(*) FROM "WebhookDeliveries" """, ct)).ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-T36")]
    public async Task Post_SameDeliveryTwice_StoredOnceProcessedOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, _) = await SeedRemediationAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs, Settings);
        using var client = api.CreateClient();
        var body = Payload("workflow_run.completed.json");

        var first = await client.SendAsync(Request(body, "delivery-1", Sign(body)), ct);
        var second = await client.SendAsync(Request(body, "delivery-1", Sign(body)), ct);

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await JsonAsync(first, ct)).GetProperty("status").GetString().ShouldBe("queued");
        (await JsonAsync(second, ct)).GetProperty("status").GetString().ShouldBe("duplicate");
        (await CountAsync(cs, """SELECT count(*) FROM "WebhookDeliveries" """, ct)).ShouldBe(1);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'webhook.process'""", ct)).ShouldBe(1);

        var (sut, events, orchestrator) = Processor(cs);
        await sut.ProcessDeliveryAsync("delivery-1", ct);
        await sut.ProcessDeliveryAsync("delivery-1", ct); // a retried job: already processed, skipped

        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" """, ct)).ShouldBe(1);
        (await CountAsync(cs, $"""SELECT count(*) FROM "IncidentEvents" WHERE "IncidentId" = '{incident}' AND "Type" = 'PipelineStageChanged'""", ct)).ShouldBe(1);
        orchestrator.Events.Count.ShouldBe(1);
        (await ScalarAsync<string>(cs, """SELECT "Status" FROM "WebhookDeliveries" """, ct)).ShouldBe("Processed");
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Process_RequestedInProgressCompleted_UpdatesRunAndEmitsStageChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, remediation) = await SeedRemediationAsync(cs, ct);
        var (sut, _, orchestrator) = Processor(cs);

        foreach (var (file, id) in new[] { ("workflow_run.requested.json", "d-req"), ("workflow_run.in_progress.json", "d-prog"), ("workflow_run.completed.json", "d-done") })
        {
            await StoreAsync(cs, id, "workflow_run", Payload(file), ct);
            await sut.ProcessDeliveryAsync(id, ct);
        }

        await using var conn = await OpenAsync(cs, ct);
        await using (var cmd = new NpgsqlCommand("""SELECT "Workflow", "Job", "Status", "Conclusion", "RemediationId", "StartedAt", "CompletedAt" FROM "PipelineRuns" """, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            (await reader.ReadAsync(ct)).ShouldBeTrue();
            reader.GetString(0).ShouldBe("payments-ci");
            reader.IsDBNull(1).ShouldBeTrue();
            reader.GetString(2).ShouldBe("Completed");
            reader.GetString(3).ShouldBe("Success");
            reader.GetGuid(4).ShouldBe(remediation);
            reader.IsDBNull(5).ShouldBeFalse();
            reader.IsDBNull(6).ShouldBeFalse();
            (await reader.ReadAsync(ct)).ShouldBeFalse();
        }

        var statuses = await StageStatusesAsync(cs, incident, ct);
        statuses.ShouldBe(["Queued", "InProgress", "Completed"]);
        orchestrator.Events.Select(e => e.Status).ShouldBe([PipelineRunStatus.Queued, PipelineRunStatus.InProgress, PipelineRunStatus.Completed]);
        orchestrator.Events.ShouldAllBe(e => e.RemediationId == remediation && e.HeadBranch == FixBranch && e.RunId == 9001001);
        orchestrator.Events[^1].Conclusion.ShouldBe(PipelineConclusion.Success);
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Process_CompletedThenInProgress_StaysCompleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, _) = await SeedRemediationAsync(cs, ct);
        var (sut, _, orchestrator) = Processor(cs);

        await StoreAsync(cs, "d-done", "workflow_run", Payload("workflow_run.completed.json"), ct);
        await sut.ProcessDeliveryAsync("d-done", ct);
        await StoreAsync(cs, "d-late", "workflow_run", Payload("workflow_run.in_progress.json"), ct);
        await sut.ProcessDeliveryAsync("d-late", ct);

        (await ScalarAsync<string>(cs, """SELECT "Status" FROM "PipelineRuns" """, ct)).ShouldBe("Completed");
        (await StageStatusesAsync(cs, incident, ct)).ShouldBe(["Completed"]);
        orchestrator.Events.Count.ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Process_MergedPrThenCdJobWaiting_LinkedByMergeCommitAndActionRequired()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, remediation) = await SeedRemediationAsync(cs, ct);
        var (sut, _, orchestrator) = Processor(cs);

        await StoreAsync(cs, "d-merged", "pull_request", Payload("pull_request.closed_merged.json"), ct);
        await sut.ProcessDeliveryAsync("d-merged", ct);
        await StoreAsync(cs, "d-waiting", "workflow_job", Payload("workflow_job.waiting.json"), ct);
        await sut.ProcessDeliveryAsync("d-waiting", ct);

        (await ScalarAsync<string>(cs, $"""SELECT "MergeCommitSha" FROM "Remediations" WHERE "Id" = '{remediation}'""", ct)).ShouldBe(MergeSha);
        (await ScalarAsync<string>(cs, """SELECT "Job" FROM "PipelineRuns" """, ct)).ShouldBe("production");
        (await ScalarAsync<string>(cs, """SELECT "Conclusion" FROM "PipelineRuns" """, ct)).ShouldBe("ActionRequired");
        (await ScalarAsync<Guid>(cs, """SELECT "RemediationId" FROM "PipelineRuns" """, ct)).ShouldBe(remediation);
        (await StageStatusesAsync(cs, incident, ct)).ShouldBe(["Queued"]);
        orchestrator.Events.Select(e => e.Workflow).ShouldBe(["pull_request", "payments-cd"]);
        orchestrator.Events[0].RemediationId.ShouldBe(remediation);
        orchestrator.Events[1].Conclusion.ShouldBe(PipelineConclusion.ActionRequired);
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Process_UntrackedWorkflow_IgnoredNoRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (sut, _, orchestrator) = Processor(cs);

        await StoreAsync(cs, "d-other", "workflow_run", Payload("workflow_run.completed.json").Replace("\"payments-ci\"", "\"backend-ci\""), ct);
        await sut.ProcessDeliveryAsync("d-other", ct);

        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" """, ct)).ShouldBe(0);
        (await ScalarAsync<string>(cs, """SELECT "Status" FROM "WebhookDeliveries" """, ct)).ShouldBe("Ignored");
        orchestrator.Events.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Poll_OpenRunWithoutWebhooks_GatewayStateApplied()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, _) = await SeedRemediationAsync(cs, ct);
        var (sut, _, _) = Processor(cs, AdapterMode.Real);
        await StoreAsync(cs, "d-req", "workflow_run", Payload("workflow_run.requested.json"), ct);
        await sut.ProcessDeliveryAsync("d-req", ct);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'pipeline.poll' AND "Status" = 'Queued'""", ct)).ShouldBe(1);

        var gateway = Substitute.For<IPipelineGateway>();
        gateway.GetRunAsync(Arg.Any<string?>(), 9001001, Arg.Any<CancellationToken>()).Returns(new PipelineRunInfo(
            9001001, "payments-ci", PipelineRunStatus.Completed, PipelineConclusion.Success, "https://github.com/example-org/sentinel-demo/actions/runs/9001001",
            [new PipelineJobInfo("build-test", PipelineRunStatus.Completed, PipelineConclusion.Success, null)]));

        var stillOpen = await sut.PollAsync(gateway, ct);

        stillOpen.ShouldBeFalse();
        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" WHERE "Status" = 'Completed'""", ct)).ShouldBe(2);
        (await StageStatusesAsync(cs, incident, ct)).ShouldBe(["Queued", "Completed", "Completed"]);
        (await ScalarAsync<string>(cs, """SELECT "DeliveryId" FROM "PipelineRuns" WHERE "Job" IS NULL""", ct)).ShouldStartWith("poll:9001001:1:-:Completed");
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Poll_ManyOpenRuns_NewestBatchOnlyAndNoneGitHubHasEnded()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedRemediationAsync(cs, ct);
        var limits = new PipelineOptions { PollBatchSize = 2 };
        var (sut, _, _) = Processor(cs, AdapterMode.Real, limits);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var now = DateTimeOffset.UtcNow;
            PipelineRun Run(long id, DateTimeOffset? started) => new()
            {
                Id = Guid.NewGuid(), ExternalRunId = id, Workflow = "payments-ci", Status = PipelineRunStatus.InProgress,
                StartedAt = started, Url = $"https://github.com/example-org/sentinel-demo/actions/runs/{id}", DeliveryId = $"d-{id}",
            };
            db.PipelineRuns.AddRange(Run(1, now), Run(2, now.AddDays(-20)), Run(3, null), Run(4, now - limits.PollGiveUpAfter - TimeSpan.FromHours(1)));
            await db.SaveChangesAsync(ct);
        }

        var asked = new List<long>();
        var gateway = Substitute.For<IPipelineGateway>();
        gateway.GetRunAsync(Arg.Any<string?>(), Arg.Do<long>(asked.Add), Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException("offline"));

        (await sut.PollAsync(gateway, ct)).ShouldBeTrue();

        asked.ShouldBe([3, 2]);
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    public async Task Poll_FakePipelineAdapter_DoesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (sut, _, _) = Processor(cs);
        var gateway = Substitute.For<IPipelineGateway>();

        (await sut.PollAsync(gateway, ct)).ShouldBeFalse();
        await gateway.DidNotReceiveWithAnyArgs().GetRunAsync(default, default, default);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Process_FailedRunRerunInGitHub_MovesOnToTheNewAttemptAndIgnoresTheOldOne()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, _) = await SeedRemediationAsync(cs, ct);
        var (sut, _, orchestrator) = Processor(cs);
        var failed = Payload("workflow_run.completed.json").Replace("\"conclusion\": \"success\"", "\"conclusion\": \"failure\"");

        await StoreAsync(cs, "d-failed", "workflow_run", failed, ct);
        await sut.ProcessDeliveryAsync("d-failed", ct);
        await StoreAsync(cs, "d-rerun", "workflow_run", Attempt2(Payload("workflow_run.in_progress.json")), ct);
        await sut.ProcessDeliveryAsync("d-rerun", ct);
        await StoreAsync(cs, "d-late", "workflow_run", failed.Replace("\"failure\"", "\"cancelled\""), ct);
        await sut.ProcessDeliveryAsync("d-late", ct); // attempt 1, arriving after attempt 2 started

        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" """, ct)).ShouldBe(1);
        (await ScalarAsync<int>(cs, """SELECT "Attempt" FROM "PipelineRuns" """, ct)).ShouldBe(2);
        (await ScalarAsync<string>(cs, """SELECT "Status" FROM "PipelineRuns" """, ct)).ShouldBe("InProgress");
        (await CountAsync(cs, """SELECT count(*) FROM "PipelineRuns" WHERE "CompletedAt" IS NULL AND "Conclusion" IS NULL""", ct)).ShouldBe(1);
        (await StageStatusesAsync(cs, incident, ct)).ShouldBe(["Completed", "InProgress"]);
        orchestrator.Events.Select(e => (e.Attempt, e.Conclusion)).ShouldBe([(1, PipelineConclusion.Failure), (2, null)]);

        static string Attempt2(string body)
        {
            var changed = System.Text.RegularExpressions.Regex.Replace(body, "\"run_attempt\": ?1", "\"run_attempt\": 2");
            changed.ShouldContain("\"run_attempt\": 2");
            return changed;
        }
    }

    [Theory]
    [InlineData("Example-Org", "sentinel-demo", true)]
    [InlineData("example-org", "another-repo", false)]
    [Trait("Id", "PL-24")]
    public async Task Process_FixBranchName_CountsOnlyInTheServicesOwnRepository(string owner, string name, bool linked)
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (_, remediation) = await SeedRemediationAsync(cs, ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Repositories.Add(new Repository { Id = Guid.NewGuid(), ProjectId = db.Projects.Single().Id, Owner = owner, Name = name, DefaultBranch = "main" });
            await db.SaveChangesAsync(ct);
        }

        var (sut, _, orchestrator) = Processor(cs);
        await StoreAsync(cs, "d-run", "workflow_run", Payload("workflow_run.completed.json"), ct);
        await sut.ProcessDeliveryAsync("d-run", ct);
        await StoreAsync(cs, "d-merged", "pull_request", Payload("pull_request.closed_merged.json"), ct);
        await sut.ProcessDeliveryAsync("d-merged", ct);

        orchestrator.Events[0].RemediationId.ShouldBe(linked ? remediation : null);
        (await CountAsync(cs, """SELECT count(*) FROM "Remediations" WHERE "MergeCommitSha" IS NOT NULL""", ct)).ShouldBe(linked ? 1 : 0);
        orchestrator.Events.Count.ShouldBe(linked ? 2 : 1);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Process_WorkflowNamedOnAService_TrackedWithoutConfiguration()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (_, remediation) = await SeedRemediationAsync(cs, ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Services.Single().Delivery.CiWorkflow = "orders-ci";
            await db.SaveChangesAsync(ct);
        }

        var (sut, _, orchestrator) = Processor(cs);
        await StoreAsync(cs, "d-old", "workflow_run", Payload("workflow_run.completed.json"), ct);
        await sut.ProcessDeliveryAsync("d-old", ct);
        await StoreAsync(cs, "d-new", "workflow_run", Payload("workflow_run.completed.json").Replace("\"payments-ci\"", "\"orders-ci\""), ct);
        await sut.ProcessDeliveryAsync("d-new", ct);

        var seen = orchestrator.Events.ShouldHaveSingleItem();
        seen.Workflow.ShouldBe("orders-ci");
        seen.RemediationId.ShouldBe(remediation);
    }

    [Fact]
    [Trait("Id", "PL-T37")]
    [Trait("Id", "PL-24")]
    public async Task Process_RollbackRun_LinkedByTheKeyInItsRunName()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (incident, _) = await SeedRemediationAsync(cs, ct);
        var rollback = Guid.NewGuid();
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Remediations.Add(new Remediation { Id = rollback, IncidentId = incident, Kind = RemediationKind.Rollback, Status = RemediationStatus.Approved, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(ct);
        }

        var (sut, _, orchestrator) = Processor(cs);
        var body = Payload("workflow_run.completed.json")
            .Replace("\"name\": \"payments-ci\"", $"\"name\": \"any-rollback\", \"display_title\": \"rollback:{rollback} INC-1042 to production\"")
            .Replace("\"success\"", "\"failure\"").Replace(FixBranch, "main");
        await StoreAsync(cs, "d-rollback", "workflow_run", body, ct);
        await sut.ProcessDeliveryAsync("d-rollback", ct);

        var seen = orchestrator.Events.ShouldHaveSingleItem();
        seen.RemediationId.ShouldBe(rollback);
        seen.Conclusion.ShouldBe(PipelineConclusion.Failure);
        (await StageStatusesAsync(cs, incident, ct)).ShouldBe(["Completed"]);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Process_FixPullRequestClosedUnmerged_ReportedAsCancelled()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (_, remediation) = await SeedRemediationAsync(cs, ct);
        var (sut, _, orchestrator) = Processor(cs);
        var body = Payload("pull_request.closed_merged.json").Replace("\"merged\": true", "\"merged\": false");

        await StoreAsync(cs, "d-closed", "pull_request", body, ct);
        await sut.ProcessDeliveryAsync("d-closed", ct);
        await StoreAsync(cs, "d-someone", "pull_request", body.Replace(FixBranch, "feature/x"), ct);
        await sut.ProcessDeliveryAsync("d-someone", ct);

        var seen = orchestrator.Events.ShouldHaveSingleItem();
        (seen.Workflow, seen.Conclusion, seen.RemediationId).ShouldBe((PipelineWorkflows.PullRequest, PipelineConclusion.Cancelled, remediation));
        (await CountAsync(cs, """SELECT count(*) FROM "Remediations" WHERE "MergeCommitSha" IS NOT NULL""", ct)).ShouldBe(0);
        (await CountAsync(cs, """SELECT count(*) FROM "WebhookDeliveries" WHERE "Status" = 'Ignored'""", ct)).ShouldBe(1);
    }

    private static (PipelineEventProcessor Sut, IEventPublisher Events, RecordingOrchestrator Orchestrator) Processor(
        string cs, AdapterMode pipeline = AdapterMode.Fake, PipelineOptions? options = null)
    {
        var factory = PostgresFixture.CreateFactory(cs);
        var clock = new SystemClock();
        var events = new PersistingEventPublisher(factory, Options.Create(new EventOptions { ValidateSchema = true }), clock);
        var orchestrator = new RecordingOrchestrator();
        var sut = new PipelineEventProcessor(factory, events, orchestrator, Options.Create(options ?? new PipelineOptions()),
            Options.Create(new SentinelAdapterOptions { Pipeline = pipeline }), clock, NullLogger<PipelineEventProcessor>.Instance);
        return (sut, events, orchestrator);
    }

    private static async Task<(Guid Incident, Guid Remediation)> SeedRemediationAsync(string cs, CancellationToken ct)
    {
        var incident = await SchemaTests.SeedIncidentAsync(cs, ct);
        var remediation = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = RemediationKind.CodePatch, Status = RemediationStatus.PullRequestOpened,
            BranchName = FixBranch, Diff = "diff", CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = PostgresFixture.CreateContext(cs);
        db.Remediations.Add(remediation);
        await db.SaveChangesAsync(ct);
        return (incident.Id, remediation.Id);
    }

    private static async Task StoreAsync(string cs, string deliveryId, string evt, string body, CancellationToken ct) =>
        (await new WebhookIntake(PostgresFixture.CreateFactory(cs)).AcceptAsync(deliveryId, evt, body, ct)).ShouldBeTrue();

    private static async Task<List<string>> StageStatusesAsync(string cs, Guid incident, CancellationToken ct)
    {
        await using var conn = await OpenAsync(cs, ct);
        await using var cmd = new NpgsqlCommand(
            """SELECT "Payload"->>'status' FROM "IncidentEvents" WHERE "IncidentId" = @id AND "Type" = 'PipelineStageChanged' ORDER BY "Sequence" """, conn);
        cmd.Parameters.AddWithValue("id", incident);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static string Payload(string file) => File.ReadAllText(RepoPaths.File("tests", "Sentinel.IntegrationTests", "Webhooks", "Payloads", file));

    private static string Sign(string body) => GitHubWebhookSignature.Sign(Secret, Encoding.UTF8.GetBytes(body));

    private static HttpRequestMessage Request(string body, string deliveryId, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/github")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-GitHub-Event", "workflow_run");
        request.Headers.Add("X-GitHub-Delivery", deliveryId);
        if (signature is not null)
        {
            request.Headers.Add("X-Hub-Signature-256", signature);
        }

        return request;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();

    private static async Task<NpgsqlConnection> OpenAsync(string cs, CancellationToken ct)
    {
        var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static async Task<long> CountAsync(string cs, string sql, CancellationToken ct) => await ScalarAsync<long>(cs, sql, ct);

    private static async Task<T> ScalarAsync<T>(string cs, string sql, CancellationToken ct)
    {
        await using var conn = await OpenAsync(cs, ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private sealed class RecordingOrchestrator : IOrchestrator
    {
        public List<PipelineEvent> Events { get; } = [];

        public Task StartInvestigationAsync(Guid incidentId, CancellationToken ct) => Task.CompletedTask;

        public Task OnApprovalAsync(Guid remediationId, ApprovalDecision d, CancellationToken ct) => Task.CompletedTask;

        public Task OnPipelineEventAsync(PipelineEvent e, CancellationToken ct)
        {
            Events.Add(e);
            return Task.CompletedTask;
        }

        public Task OnDeploymentAsync(Guid deploymentId, CancellationToken ct) => Task.CompletedTask;
    }
}
