using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using NSubstitute;
using Sentinel.Api.Auth;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Remediations;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Api;

/// <summary>PL-18 write routes: approval guards (PL-T39), the approval race (PL-T40), CT-12 at the API, rollbacks.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class WriteApiTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<IncidentState, ValidationOutcome?, string> WrongStates => new()
    {
        { IncidentState.Validating, ValidationOutcome.Passed, "Validating" },
        { IncidentState.ValidationFailed, ValidationOutcome.Failed, "ValidationFailed" },
        { IncidentState.AwaitingApproval, ValidationOutcome.Failed, "AwaitingApproval" },
        { IncidentState.AwaitingApproval, null, "AwaitingApproval" },
        { IncidentState.Approved, ValidationOutcome.Passed, "Approved" },
    };

    [Theory]
    [MemberData(nameof(WrongStates))]
    [Trait("Id", "PL-T39")]
    public async Task Approve_WrongState_409InvalidStateNothingStored(IncidentState state, ValidationOutcome? validation, string currentState)
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, state, validation, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var response = await client.PostAsync($"/api/v1/remediations/{seed.Remediation}/approve", null, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = await JsonAsync(response, ct);
        problem.GetProperty("type").GetString().ShouldBe("https://sentinel.dev/problems/invalid-state");
        problem.GetProperty("currentState").GetString().ShouldBe(currentState);
        (await CountAsync(cs, """SELECT count(*) FROM "Approvals" """, ct)).ShouldBe(0);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'approval.recorded'""", ct)).ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Approve_NotLatestAttempt_409()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.AwaitingApproval, ValidationOutcome.Passed, ct);
        await AddAttemptAsync(cs, seed.Incident, 2, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var response = await client.PostAsync($"/api/v1/remediations/{seed.Remediation}/approve", null, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await JsonAsync(response, ct)).GetProperty("detail").GetString()!.ShouldContain("latest attempt");
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Reject_ReasonMissingOrShort_400WithFieldError_ValidReason200()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.AwaitingApproval, ValidationOutcome.Passed, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);
        var url = $"/api/v1/remediations/{seed.Remediation}/reject";

        var missing = await client.PostAsJsonAsync(url, new { }, ct);
        var shortReason = await client.PostAsJsonAsync(url, new { reason = "   too short " }, ct);
        var ok = await client.PostAsJsonAsync(url, new { reason = "  The fix hides the leak instead of disposing.  " }, ct);
        var again = await client.PostAsJsonAsync(url, new { reason = "Second opinion, also a rejection." }, ct);

        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        shortReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await JsonAsync(shortReason, ct)).GetProperty("errors");
        errors.EnumerateObject().Select(p => p.Name.ToLowerInvariant()).ShouldContain("reason");
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        var approval = await JsonAsync(ok, ct);
        approval.GetProperty("decision").GetString().ShouldBe("Rejected");
        approval.GetProperty("reason").GetString().ShouldBe("The fix hides the leak instead of disposing.");
        approval.GetProperty("userId").GetGuid().ShouldBe(seed.User.Id);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // The orchestrator moves a code patch to Rejected (OnApprovalAsync); the endpoint only records the decision.
        (await ScalarAsync<string>(cs, $"""SELECT "Status" FROM "Remediations" WHERE "Id" = '{seed.Remediation}'""", ct)).ShouldBe("Validated");
        var events = api.Services.GetRequiredService<RecordingEventPublisher>().Events.Where(e => e.Type == IncidentEventTypes.ApprovalRecorded).ToList();
        events.Count.ShouldBe(1);
        JsonDocument.Parse(events[0].Payload).RootElement.GetProperty("decision").GetString().ShouldBe("Rejected");
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Approve_AllGuardsHold_200OneApprovalJobAndEvent_IdempotencyKeyReplays()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.AwaitingApproval, ValidationOutcome.Passed, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);
        using var viewer = api.CreateClientAs(UserRole.Viewer);
        var url = $"/api/v1/remediations/{seed.Remediation}/approve";

        (await viewer.PostAsync(url, null, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var first = await client.SendAsync(WithKey(url, "click-1", new { comment = "ship it" }), ct);
        var replay = await client.SendAsync(WithKey(url, "click-1", null), ct);
        var noKey = await client.PostAsync(url, null, ct);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        var approval = await JsonAsync(first, ct);
        (await JsonAsync(replay, ct)).GetProperty("id").GetGuid().ShouldBe(approval.GetProperty("id").GetGuid());
        approval.GetProperty("decision").GetString().ShouldBe("Approved");
        approval.GetProperty("reason").GetString().ShouldBe("ship it");
        noKey.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CountAsync(cs, """SELECT count(*) FROM "Approvals" """, ct)).ShouldBe(1);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'approval.recorded'""", ct)).ShouldBe(1);
        // The orchestrator moves a code patch to Approved (OnApprovalAsync); the endpoint only records the decision.
        (await ScalarAsync<string>(cs, $"""SELECT "Status" FROM "Remediations" WHERE "Id" = '{seed.Remediation}'""", ct)).ShouldBe("Validated");
        api.Services.GetRequiredService<RecordingEventPublisher>().Events.Count(e => e.Type == IncidentEventTypes.ApprovalRecorded).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-T40")]
    public async Task Approve_TwoApproversInParallel_One200One409OneRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.AwaitingApproval, ValidationOutcome.Passed, ct);
        var second = await SeedUserAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        using var alice = Approver(api, seed.User);
        using var bob = Approver(api, second);
        var url = $"/api/v1/remediations/{seed.Remediation}/approve";

        for (var round = 0; round < 1; round++)
        {
            var responses = await Task.WhenAll(
                alice.PostAsync(url, null, ct), bob.PostAsync(url, null, ct), alice.PostAsync(url, null, ct), bob.PostAsync(url, null, ct));

            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(3);
        }

        (await CountAsync(cs, """SELECT count(*) FROM "Approvals" """, ct)).ShouldBe(1);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'approval.recorded'""", ct)).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "CT-12")]
    public async Task Investigate_Twice_202SameJob_ClosedIncident409()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.Detected, null, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var first = await client.PostAsync($"/api/v1/incidents/{seed.Key}/investigate", null, ct);
        var second = await client.PostAsync($"/api/v1/incidents/{seed.Incident}/investigate", null, ct);

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await JsonAsync(second, ct)).GetProperty("id").GetString().ShouldBe((await JsonAsync(first, ct)).GetProperty("id").GetString());
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'incident.run'""", ct)).ShouldBe(1);

        await SetStateAsync(cs, seed.Incident, IncidentState.Closed, ct);
        var closed = await client.PostAsync($"/api/v1/incidents/{seed.Key}/investigate", null, ct);
        closed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await JsonAsync(closed, ct)).GetProperty("currentState").GetString().ShouldBe("Closed");
        (await client.PostAsync("/api/v1/incidents/INC-0000/investigate", null, ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task CreateThenClose_DetectedWithKey_CloseOnlyFromAllowedStates()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.Investigating, null, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var created = await client.PostAsJsonAsync("/api/v1/incidents", new { serviceId = seed.Service, title = "Checkout latency", severity = "High" }, ct);
        var invalid = await client.PostAsJsonAsync("/api/v1/incidents", new { serviceId = seed.Service, title = "", severity = "High" }, ct);
        var unknownService = await client.PostAsJsonAsync("/api/v1/incidents", new { serviceId = Guid.NewGuid(), title = "x", severity = "Low" }, ct);
        var notClosable = await client.PostAsync($"/api/v1/incidents/{seed.Key}/close", null, ct);

        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var incident = await JsonAsync(created, ct);
        incident.GetProperty("state").GetString().ShouldBe("Detected");
        incident.GetProperty("key").GetString()!.ShouldMatch("^INC-[0-9]+$");
        incident.GetProperty("key").GetString().ShouldNotBe(seed.Key);
        created.Headers.Location!.ToString().ShouldEndWith(incident.GetProperty("key").GetString()!);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknownService.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        notClosable.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await SetStateAsync(cs, seed.Incident, IncidentState.Resolved, ct);
        var tooLong = await client.PostAsJsonAsync($"/api/v1/incidents/{seed.Key}/close", new { reason = new string('x', 501) }, ct);
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var closed = await client.PostAsync($"/api/v1/incidents/{seed.Key}/close", null, ct);
        closed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(closed, ct)).GetProperty("state").GetString().ShouldBe("Closed");
        var events = api.Services.GetRequiredService<RecordingEventPublisher>().Events;
        events.ShouldContain(e => e.Type == IncidentEventTypes.IncidentDetected);
        events.ShouldContain(e => e.Type == IncidentEventTypes.IncidentStateChanged && e.IncidentId == seed.Incident);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Close_DetectedFalseAlarm_ClosedWithReasonOnTheTimeline()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.Detected, null, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var closed = await client.PostAsJsonAsync($"/api/v1/incidents/{seed.Key}/close", new { reason = " Planned load test. " }, ct);

        closed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(closed, ct)).GetProperty("state").GetString().ShouldBe("Closed");
        var payload = JsonDocument.Parse(api.Services.GetRequiredService<RecordingEventPublisher>().Events
            .Single(e => e.Type == IncidentEventTypes.IncidentStateChanged && e.IncidentId == seed.Incident).Payload).RootElement;
        payload.GetProperty("from").GetString().ShouldBe("Detected");
        payload.GetProperty("reason").GetString().ShouldBe("Planned load test.");
        payload.GetProperty("userId").GetGuid().ShouldBe(seed.User.Id);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task RejectRollback_Proposed_RejectedOnceNothingDispatchedAndANewOneCanBeProposed()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.VerifyingRecovery, ValidationOutcome.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.0", Now.AddHours(-3), VerificationResultKind.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.2", Now.AddHours(-1), VerificationResultKind.Passed, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);
        var propose = $"/api/v1/services/{seed.Service}/rollback";
        var proposal = new { environment = "production", reason = "checkout errors after 1.4.2" };
        var id = (await JsonAsync(await client.PostAsJsonAsync(propose, proposal, ct), ct)).GetProperty("id").GetGuid();

        var duplicate = await client.PostAsJsonAsync(propose, proposal, ct);
        var shortReason = await client.PostAsJsonAsync($"/api/v1/rollbacks/{id}/reject", new { reason = "no" }, ct);
        var rejected = await client.PostAsJsonAsync($"/api/v1/rollbacks/{id}/reject", new { reason = "The errors came from the provider." }, ct);
        var approveAfter = await client.PostAsync($"/api/v1/rollbacks/{id}/approve", null, ct);
        var again = await client.PostAsJsonAsync(propose, proposal, ct);

        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict); // one open proposal per environment
        shortReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(rejected, ct)).GetProperty("status").GetString().ShouldBe("Rejected");
        approveAfter.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        again.StatusCode.ShouldBe(HttpStatusCode.Created);
        var gateway = new SimulatedPipelineGateway(new SystemClock(), Options.Create(new SimulatedPipelineOptions()));
        await api.Services.GetRequiredService<ApprovalCommands>().DispatchRollbackAsync(id, gateway, ct);
        gateway.Dispatched.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Pipeline_PrFromGatewayRecordAndRunsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.CIRunning, ValidationOutcome.Passed, ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.IdempotencyKeys.Add(new Sentinel.Infrastructure.Persistence.Entities.IdempotencyKey
            {
                Key = $"pr:{seed.Key}:abc", Operation = "OpenPullRequest", CreatedAt = Now,
                Result = $$"""{"number":57,"url":"https://github.com/acme/payments/pull/57","branch":"sentinel/fix-{{seed.Key}}","headSha":"{{new string('a', 40)}}"}""",
            });
            db.PipelineRuns.AddRange(
                new PipelineRun { Id = Guid.NewGuid(), RemediationId = seed.Remediation, ExternalRunId = 2, DeliveryId = "d2", Workflow = "payments-cd", Status = PipelineRunStatus.Queued, Url = "https://github.com/r/2", StartedAt = Now.AddMinutes(5) },
                new PipelineRun { Id = Guid.NewGuid(), RemediationId = seed.Remediation, ExternalRunId = 1, DeliveryId = "d1", Workflow = "payments-ci", Status = PipelineRunStatus.Completed, Conclusion = PipelineConclusion.Success, Url = "https://github.com/r/1", StartedAt = Now, CompletedAt = Now.AddMinutes(2) });
            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var viewer = api.CreateClientAs(UserRole.Viewer);

        var pipeline = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/remediations/{seed.Remediation}/pipeline", ct);

        pipeline.GetProperty("pullRequest").GetProperty("number").GetInt32().ShouldBe(57);
        pipeline.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("workflow").GetString()).ShouldBe(["payments-ci", "payments-cd"]);
        pipeline.GetProperty("runs")[0].GetProperty("conclusion").GetString().ShouldBe("Success");
        (await viewer.GetAsync($"/api/v1/remediations/{Guid.NewGuid()}/pipeline", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Rollback_TargetsNewestVerifiedNeverUnverified_ApproveOnce_DispatchOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.VerifyingRecovery, ValidationOutcome.Passed, ct);
        var verified = await AddDeploymentAsync(cs, seed, "1.4.0", Now.AddHours(-3), VerificationResultKind.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.1", Now.AddHours(-2), null, ct);                         // never verified
        await AddDeploymentAsync(cs, seed, "1.4.1b", Now.AddHours(-1.5), VerificationResultKind.Failed, ct); // failed its gate
        await AddDeploymentAsync(cs, seed, "1.4.2", Now.AddHours(-1), VerificationResultKind.Passed, ct);  // current
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);
        var url = $"/api/v1/services/{seed.Service}/rollback";

        var unverified = await client.PostAsJsonAsync(url, new { environment = "production", targetVersion = "1.4.1", reason = "checkout errors" }, ct);
        var current = await client.PostAsJsonAsync(url, new { environment = "production", targetVersion = "1.4.2", reason = "checkout errors" }, ct);
        var noReason = await client.PostAsJsonAsync(url, new { environment = "production" }, ct);
        var proposed = await client.PostAsJsonAsync(url, new { environment = "production", reason = "checkout errors after 1.4.2" }, ct);

        unverified.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        current.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        proposed.StatusCode.ShouldBe(HttpStatusCode.Created);
        var rollback = await JsonAsync(proposed, ct);
        var rollbackId = rollback.GetProperty("id").GetGuid();
        rollback.GetProperty("targetVersion").GetString().ShouldBe("1.4.0");
        rollback.GetProperty("targetImageTag").GetString().ShouldBe("ghcr.io/acme/payments-api:1.4.0-abc1234");
        rollback.GetProperty("status").GetString().ShouldBe("Proposed");
        rollback.GetProperty("incidentId").GetGuid().ShouldBe(seed.Incident); // attached to the open incident
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'approval.recorded'""", ct)).ShouldBe(0); // proposing never dispatches

        var approved = await client.PostAsync($"/api/v1/rollbacks/{rollbackId}/approve", null, ct);
        var twice = await client.PostAsync($"/api/v1/rollbacks/{rollbackId}/approve", null, ct);

        approved.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await JsonAsync(approved, ct)).GetProperty("status").GetString().ShouldBe("Approved");
        twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'approval.recorded'""", ct)).ShouldBe(1);

        // Worker side, run twice as a retried job would.
        var gateway = new SimulatedPipelineGateway(new SystemClock(), Options.Create(new SimulatedPipelineOptions()));
        var commands = api.Services.GetRequiredService<ApprovalCommands>();
        await commands.DispatchRollbackAsync(rollbackId, gateway, ct);
        await commands.DispatchRollbackAsync(rollbackId, gateway, ct);

        var dispatch = gateway.Dispatched.ShouldHaveSingleItem();
        dispatch.Workflow.ShouldBe("rollback.yml");
        dispatch.Inputs["image_tag"].ShouldBe("1.4.0-abc1234");
        dispatch.Inputs["environment"].ShouldBe("production");
        dispatch.Inputs["incident_key"].ShouldBe(seed.Key);
        dispatch.Inputs["idempotency_key"].ShouldBe($"rollback:{rollbackId}");
        (await commands.GetRollbackAsync(rollbackId, ct)).Status.ShouldBe(RollbackStatus.Dispatched);
        // PL-22: the remediation reads carry the target and the progress; a code patch has none.
        var shown = await JsonAsync(await client.GetAsync($"/api/v1/remediations/{rollbackId}", ct), ct);
        shown.GetProperty("rollback").GetProperty("environment").GetString().ShouldBe("production");
        shown.GetProperty("rollback").GetProperty("targetVersion").GetString().ShouldBe("1.4.0");
        shown.GetProperty("rollback").GetProperty("status").GetString().ShouldBe("Dispatched");
        var listed = await JsonAsync(await client.GetAsync($"/api/v1/incidents/{seed.Incident}/remediations", ct), ct);
        listed.EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "Rollback").GetProperty("rollback").GetProperty("status").GetString().ShouldBe("Dispatched");
        listed.EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "CodePatch").GetProperty("rollback").ValueKind.ShouldBe(JsonValueKind.Null);
        var triggered = api.Services.GetRequiredService<RecordingEventPublisher>().Events.Where(e => e.Type == IncidentEventTypes.RollbackTriggered).ToList();
        triggered.Count.ShouldBe(1);
        JsonDocument.Parse(triggered[0].Payload).RootElement.GetProperty("deploymentId").GetGuid().ShouldBe(verified);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Rollback_ServiceWithItsOwnWorkflow_DispatchedInItsRepository_WithoutOne409()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.VerifyingRecovery, ValidationOutcome.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.0", Now.AddHours(-3), VerificationResultKind.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.2", Now.AddHours(-1), VerificationResultKind.Passed, ct);
        var repository = Guid.NewGuid();
        await SetAsync(null);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);
        var propose = $"/api/v1/services/{seed.Service}/rollback";
        var proposal = new { environment = "production", reason = "checkout errors after 1.4.2" };

        var without = await client.PostAsJsonAsync(propose, proposal, ct);
        without.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await JsonAsync(without, ct)).GetProperty("detail").GetString()!.ShouldContain("rollback workflow");

        await SetAsync("orders-rollback.yml");
        var id = (await JsonAsync(await client.PostAsJsonAsync(propose, proposal, ct), ct)).GetProperty("id").GetGuid();
        (await client.PostAsync($"/api/v1/rollbacks/{id}/approve", null, ct)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var gateway = Substitute.For<Sentinel.Contracts.IPipelineGateway>();
        await api.Services.GetRequiredService<ApprovalCommands>().DispatchRollbackAsync(id, gateway, ct);

        var sent = gateway.ReceivedCalls().ShouldHaveSingleItem().GetArguments();
        sent[0].ShouldBe(repository.ToString());
        sent[1].ShouldBe("orders-rollback.yml");

        async Task SetAsync(string? workflow)
        {
            await using var db = PostgresFixture.CreateContext(cs);
            var service = db.Services.Single();
            if (!db.Repositories.Any())
            {
                db.Repositories.Add(new Repository { Id = repository, ProjectId = service.ProjectId, Owner = "acme", Name = "orders", DefaultBranch = "main" });
                await db.SaveChangesAsync(ct);
            }

            (service.RepositoryId, service.Delivery.RollbackWorkflow) = (repository, workflow);
            await db.SaveChangesAsync(ct);
        }
    }

    [Fact]
    [Trait("Id", "PL-T39")]
    public async Task Rollback_NoVerifiedVersion_409()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, IncidentState.VerifyingRecovery, ValidationOutcome.Passed, ct);
        await AddDeploymentAsync(cs, seed, "1.4.1", Now.AddHours(-2), null, ct);
        await AddDeploymentAsync(cs, seed, "1.4.2", Now.AddHours(-1), VerificationResultKind.Passed, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = Approver(api, seed.User);

        var response = await client.PostAsJsonAsync($"/api/v1/services/{seed.Service}/rollback", new { environment = "production", reason = "errors" }, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await JsonAsync(response, ct)).GetProperty("detail").GetString()!.ShouldContain("No verified version");
        (await CountAsync(cs, """SELECT count(*) FROM "Remediations" WHERE "Kind" = 'Rollback'""", ct)).ShouldBe(0);
    }

    private sealed record Seed(Guid Service, Guid Production, Guid Incident, string Key, Guid Remediation, User User);

    private static async Task<Seed> SeedAsync(string cs, IncidentState state, ValidationOutcome? validation, CancellationToken ct)
    {
        var incident = await SchemaTests.SeedIncidentAsync(cs, ct);
        var user = await SeedUserAsync(cs, ct);
        await using var db = PostgresFixture.CreateContext(cs);
        var production = new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = incident.ServiceId, Name = "production", BaseUrl = "http://payments-prod:8080", RequiresApproval = true };
        var remediation = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = RemediationKind.CodePatch, Status = RemediationStatus.Validated, Attempt = 1,
            BranchName = $"sentinel/fix-{incident.Key}", Diff = "diff", CreatedAt = Now,
        };
        if (validation is { } outcome)
        {
            remediation.ValidationRuns.Add(new ValidationRun { Id = Guid.NewGuid(), Outcome = outcome, Passed = 48, Report = "{}", Logs = "", ExecutedAt = Now });
        }

        db.Environments.Add(production);
        db.Remediations.Add(remediation);
        await db.SaveChangesAsync(ct);
        await SetStateAsync(cs, incident.Id, state, ct);
        return new Seed(incident.ServiceId, production.Id, incident.Id, incident.Key, remediation.Id, user);
    }

    private static async Task<User> SeedUserAsync(string cs, CancellationToken ct)
    {
        var user = new User
        {
            Id = Guid.NewGuid(), Name = "Approver", Email = $"approver-{Guid.NewGuid():N}@test.local", PasswordHash = "not-used", Role = UserRole.Approver, CreatedAt = Now,
        };
        await using var db = PostgresFixture.CreateContext(cs);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    private static async Task AddAttemptAsync(string cs, Guid incident, int attempt, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        db.Remediations.Add(new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = incident, Kind = RemediationKind.CodePatch, Status = RemediationStatus.Proposed, Attempt = attempt, Diff = "diff", CreatedAt = Now,
        });
        await db.SaveChangesAsync(ct);
    }

    private static async Task<Guid> AddDeploymentAsync(string cs, Seed seed, string version, DateTimeOffset at, VerificationResultKind? verdict, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        var deployment = new Deployment
        {
            Id = Guid.NewGuid(), ServiceId = seed.Service, EnvironmentId = seed.Production, Version = version, CommitSha = "abc1234",
            ImageTag = $"ghcr.io/acme/payments-api:{version}-abc1234", Type = DeploymentType.Normal, Status = DeploymentStatus.Succeeded,
            TriggeredBy = "github-actions#1", StartedAt = at, FinishedAt = at,
        };
        db.Deployments.Add(deployment);
        if (verdict is { } v)
        {
            db.DeploymentVerifications.Add(new DeploymentVerification { Id = Guid.NewGuid(), DeploymentId = deployment.Id, Result = v, Reason = "test", CheckedAt = at.AddMinutes(2) });
        }

        await db.SaveChangesAsync(ct);
        return deployment.Id;
    }

    private static async Task SetStateAsync(string cs, Guid incident, IncidentState state, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""UPDATE "Incidents" SET "State" = @s WHERE "Id" = @id""", conn);
        cmd.Parameters.AddWithValue("s", state.ToString());
        cmd.Parameters.AddWithValue("id", incident);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static HttpClient Approver(SentinelApiFactory api, User user)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", api.Services.GetRequiredService<JwtTokenIssuer>().Issue(user).Token);
        return client;
    }

    private static HttpRequestMessage WithKey(string url, string key, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }

    private static async Task<long> CountAsync(string cs, string sql, CancellationToken ct) => await ScalarAsync<long>(cs, sql, ct);

    private static async Task<T> ScalarAsync<T>(string cs, string sql, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
