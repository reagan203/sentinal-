using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;
using Sentinel.Worker;
using Sentinel.Worker.Jobs;

namespace Sentinel.IntegrationTests.Jobs;

/// <summary>
/// Fake mode's pipeline (PL-14 fake): after the simulated gateway opens a fix PR, the pipeline.simulate chain must leave
/// the same facts the real repo would, so the orchestrator can carry an incident to Resolved without GitHub.
/// Steps are driven one by one with a manual clock; the worker's own DI builds every service.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class SimulatedDeliveryTests(PostgresFixture postgres)
{
    private const string Branch = "sentinel/fix-INC-9001";

    [Fact]
    public async Task PullRequestOpened_ChainRuns_CiMergeStagingGateProduction_AllLinkedToTheFix()
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, cs) = await HostAsync(ct);
        await using var _ = provider;
        var (incidentId, remediationId) = await SeedFixAsync(cs, ct);
        // Through the gateway, as the orchestrator does: it must hand the new PR to the simulation (a queued job).
        var gateway = provider.GetRequiredService<IPipelineGateway>();
        await gateway.OpenPullRequestAsync(new OpenPrRequest("repo", "INC-9001", Branch, "fix", "body", ["sentinel"], "diff --git a/x b/x", "main"), ct);
        await gateway.OpenPullRequestAsync(new OpenPrRequest("repo", "INC-9001", Branch, "fix", "body", ["sentinel"], "diff --git a/x b/x", "main"), ct);
        string queued;
        await using (var jobs = PostgresFixture.CreateContext(cs))
        {
            queued = (await jobs.Jobs.AsNoTracking().Where(j => j.Kind == SimulatedDeliveryHandler.JobKind).Select(j => j.Payload!).ToListAsync(ct)).ShouldHaveSingleItem();
        }

        var steps = await RunChainAsync(provider, JsonDocument.Parse(queued).RootElement, ct);

        steps.ShouldBe(["ci-queued", "ci-running", "ci-completed", "cd-staging", "cd-gate", "cd-production"]);
        await using var db = PostgresFixture.CreateContext(cs);
        var runs = await db.PipelineRuns.AsNoTracking().ToListAsync(ct);
        var seen = string.Join("; ", runs.Select(r => $"{r.Workflow}/{r.Job ?? "-"} {r.Status}/{r.Conclusion}"));
        runs.ShouldAllBe(r => r.RemediationId == remediationId, seen);
        runs.ShouldContain(r => r.Workflow == "payments-ci" && r.Job == null && r.Status == PipelineRunStatus.Completed && r.Conclusion == PipelineConclusion.Success, seen);
        runs.ShouldContain(r => r.Workflow == "payments-cd" && r.Job == null && r.Status == PipelineRunStatus.Completed && r.Conclusion == PipelineConclusion.Success, seen);
        runs.ShouldContain(r => r.Workflow == "payments-cd" && r.Job == "production" && r.Conclusion == PipelineConclusion.Success, seen);

        var deployments = await db.Deployments.AsNoTracking().Join(db.Environments, d => d.EnvironmentId, e => e.Id, (d, e) => new { d, e.Name }).ToListAsync(ct);
        deployments.Select(x => x.Name).Order().ShouldBe(["production", "staging"]);
        deployments.ShouldAllBe(x => x.d.Type == DeploymentType.Fix && x.d.Version == "1.0.1" && x.d.ImageTag.Contains("1.0.1"));

        // The orchestrator's view of those deployments (this query used to fail to translate on Postgres).
        var catalog = provider.GetRequiredService<IDeploymentCatalog>();
        var production = await catalog.FindLatestForIncidentAsync(incidentId, "production", ct);
        production.ShouldNotBeNull();
        production.IncidentId.ShouldBe(incidentId);
        (await catalog.GetAsync(production.Id, ct))!.Environment.ShouldBe("production");

        // PL-24: the worker's own recovery check stores the verdict; nobody has to open the Deployments screen for it.
        (await provider.GetRequiredService<IDeploymentVerifier>().VerifyAsync(production.Id, ct)).Result.ShouldBe(VerificationResultKind.Passed);
        await provider.GetRequiredService<IDeploymentVerifier>().VerifyAsync(production.Id, ct);
        (await db.DeploymentVerifications.AsNoTracking().SingleAsync(v => v.DeploymentId == production.Id, ct)).Result.ShouldBe(VerificationResultKind.Passed);
    }

    [Fact]
    public async Task PullRequestOpened_AfterAWorkerRestart_GetsItsOwnRunsAndDeployments()
    {
        var ct = TestContext.Current.CancellationToken;
        var (before, cs) = await HostAsync(ct);
        DateTimeOffset stoppedAt;
        await using (before)
        {
            await SeedFixAsync(cs, ct);
            await DeliverAsync(before, cs, "INC-9001", Branch, ct);
            stoppedAt = before.GetRequiredService<IClock>().UtcNow;
        }

        // Same database, new process: the gateway's in-memory state is gone, the stored runs are not.
        const string secondBranch = "sentinel/fix-INC-9002";
        await using var after = BuildHost(cs, stoppedAt + TimeSpan.FromSeconds(1)).Provider;
        var (secondIncident, secondFix) = await SeedFixAsync(cs, ct, "INC-9002", secondBranch);
        var steps = await DeliverAsync(after, cs, "INC-9002", secondBranch, ct);

        steps.ShouldBe(["ci-queued", "ci-running", "ci-completed", "cd-staging", "cd-gate", "cd-production"]);
        await using var db = PostgresFixture.CreateContext(cs);
        var runs = await db.PipelineRuns.AsNoTracking().Where(r => r.RemediationId == secondFix).ToListAsync(ct);
        runs.ShouldContain(r => r.Workflow == "payments-ci" && r.Job == null && r.Conclusion == PipelineConclusion.Success);
        runs.ShouldContain(r => r.Workflow == "payments-cd" && r.Job == "production" && r.Conclusion == PipelineConclusion.Success);
        var catalog = after.GetRequiredService<IDeploymentCatalog>();
        (await catalog.FindLatestForIncidentAsync(secondIncident, "staging", ct)).ShouldNotBeNull();
        (await catalog.FindLatestForIncidentAsync(secondIncident, "production", ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task RollbackDispatched_ReportsARollbackDeploymentOfTheTargetImage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, cs) = await HostAsync(ct);
        await using var _ = provider;
        var (incidentId, _) = await SeedFixAsync(cs, ct);
        var rollbackId = Guid.NewGuid();
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Remediations.Add(new Remediation { Id = rollbackId, IncidentId = incidentId, Kind = RemediationKind.Rollback, Status = RemediationStatus.Approved, CreatedAt = DateTimeOffset.UtcNow });
            db.Deployments.Add(new Deployment
            {
                Id = Guid.NewGuid(), ServiceId = DemoSeeder.ServiceId, EnvironmentId = DemoSeeder.ProductionId, Version = "1.4.1", CommitSha = "ab12cd3",
                ImageTag = "ghcr.io/acme/payments-api:1.4.1-ab12cd3", Type = DeploymentType.Normal, Status = DeploymentStatus.Succeeded,
                TriggeredBy = "github-actions", StartedAt = DateTimeOffset.UtcNow.AddHours(-1), FinishedAt = DateTimeOffset.UtcNow.AddHours(-1),
            });
            await db.SaveChangesAsync(ct);
        }

        var inputs = new Dictionary<string, string>
        {
            ["image_tag"] = "1.4.1-ab12cd3", ["environment"] = "production", ["incident_key"] = "INC-9001", ["idempotency_key"] = $"rollback:{rollbackId}",
        };
        var steps = await RunChainAsync(provider, SimulatedDeliveryHandler.RollbackPayload(inputs, 1188300), ct);

        steps.ShouldBe(["rollback"]);
        var catalog = provider.GetRequiredService<IDeploymentCatalog>();
        var rolledBack = await catalog.FindLatestForIncidentAsync(incidentId, "production", ct);
        rolledBack.ShouldNotBeNull();
        rolledBack.Type.ShouldBe(DeploymentType.Rollback);
        rolledBack.Version.ShouldBe("1.4.1");
    }

    [Theory]
    [InlineData("staging", null, 0, new[] { "ci-queued", "ci-running", "ci-completed", "cd-staging" })]
    [InlineData("staging", "00:00:30", 2, new[] { "ci-queued", "ci-running", "ci-completed", "cd-staging", "cd-staging", "cd-gate", "cd-production" })]
    [InlineData("production", "00:00:30", 2, new[] { "ci-queued", "ci-running", "ci-completed", "cd-staging", "cd-gate", "cd-production", "cd-production" })]
    [Trait("Id", "PL-24")]
    public async Task FailDeploymentTo_FirstDeploymentFails_OnlyARerunDeploysIt(string environment, string? rerunAfter, int deployed, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, cs) = await HostAsync(ct, new()
        {
            ["Sentinel:Fakes:Pipeline:FailDeploymentTo"] = environment,
            ["Sentinel:Fakes:Pipeline:RerunAfter"] = rerunAfter ?? "00:00:00",
        });
        await using var _ = provider;
        await SeedFixAsync(cs, ct);

        var steps = await DeliverAsync(provider, cs, "INC-9001", Branch, ct);

        steps.ShouldBe(expected);
        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Deployments.CountAsync(ct)).ShouldBe(deployed);
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Workflow == "payments-cd" && r.Job == null, ct);
        (run.Status, run.Conclusion).ShouldBe((PipelineRunStatus.Completed, deployed == 0 ? PipelineConclusion.Failure : PipelineConclusion.Success));
    }

    [Theory]
    [InlineData(null, "1.0.1")]
    [InlineData("1.4.1", "1.4.2")]
    [InlineData("2.0.9-rc1", "2.0.10")]
    [InlineData("latest", "1.0.1")]
    public void NextPatch_BumpsThePatchOfASemver(string? current, string expected) =>
        SimulatedDeliveryHandler.NextPatch(current).ShouldBe(expected);

    private async Task<(ServiceProvider Provider, string ConnectionString)> HostAsync(CancellationToken ct, Dictionary<string, string?>? settings = null)
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var (provider, configuration) = BuildHost(cs, DateTimeOffset.UtcNow, settings);

        await using var db = PostgresFixture.CreateContext(cs);
        await DemoSeeder.SeedAsync(db, configuration, provider.GetRequiredService<IClock>(), NullLogger.Instance, ct);
        return (provider, cs);
    }

    private static (ServiceProvider Provider, IConfiguration Configuration) BuildHost(string cs, DateTimeOffset now, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sentinel"] = cs,
            ["SENTINEL_SEED_PASSWORD"] = SentinelApiFactory.SeedPassword,
            ["Sentinel:Adapters:Store"] = "Real",
            ["Sentinel:Adapters:Events"] = "Real",
            ["Sentinel:Adapters:Pipeline"] = "Fake",
            ["Sentinel:FakeVerifier:PendingSeconds"] = "0",
        }).AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IClock>(new ManualClock(now));
        services.AddSentinelAdapters(configuration);
        services.AddSentinelWorker(configuration);
        return (services.BuildServiceProvider(), configuration);
    }

    /// <summary>Opens the fix PR through the gateway and runs the job chain it queued. Returns the steps.</summary>
    private static async Task<List<string>> DeliverAsync(ServiceProvider provider, string cs, string key, string branch, CancellationToken ct)
    {
        await provider.GetRequiredService<IPipelineGateway>()
            .OpenPullRequestAsync(new OpenPrRequest("repo", key, branch, "fix", "body", ["sentinel"], "diff --git a/x b/x", "main"), ct);
        string queued;
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var payloads = await db.Jobs.AsNoTracking().Where(j => j.Kind == SimulatedDeliveryHandler.JobKind).Select(j => j.Payload!).ToListAsync(ct);
            queued = payloads.Single(p => p.Contains(key, StringComparison.Ordinal));
        }

        return await RunChainAsync(provider, JsonDocument.Parse(queued).RootElement, ct);
    }

    private static async Task<(Guid IncidentId, Guid RemediationId)> SeedFixAsync(string cs, CancellationToken ct, string key = "INC-9001", string branch = Branch)
    {
        var incidentId = Guid.NewGuid();
        var remediationId = Guid.NewGuid();
        await using var db = PostgresFixture.CreateContext(cs);
        db.Incidents.Add(new Incident
        {
            Id = incidentId, Key = key, ServiceId = DemoSeeder.ServiceId, Title = "payments-api error rate 42%", Severity = Severity.Critical,
            State = IncidentState.PullRequestOpened, Fingerprint = $"payments-api:sim:{key}", StartedAt = DateTimeOffset.UtcNow,
        });
        db.Remediations.Add(new Remediation
        {
            Id = remediationId, IncidentId = incidentId, Kind = RemediationKind.CodePatch, Status = RemediationStatus.PullRequestOpened,
            BranchName = branch, Diff = "diff --git a/x b/x", CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return (incidentId, remediationId);
    }

    /// <summary>Runs the job, then each continuation it schedules, advancing the clock to its NotBefore. Returns the steps.</summary>
    private static async Task<List<string>> RunChainAsync(ServiceProvider provider, JsonElement first, CancellationToken ct)
    {
        var clock = (ManualClock)provider.GetRequiredService<IClock>();
        var steps = new List<string>();
        string? payload = first.GetRawText();
        while (payload is not null && steps.Count < 20)
        {
            steps.Add(JsonDocument.Parse(payload).RootElement.GetProperty("step").GetString()!);
            await using var scope = provider.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetServices<IJobHandler>().Single(h => h.Kind == SimulatedDeliveryHandler.JobKind);
            var context = new JobContext(Guid.NewGuid(), SimulatedDeliveryHandler.JobKind, null, payload, 1, 1, null);
            await handler.HandleAsync(context, ct);

            var next = context.Continuations.SingleOrDefault();
            if (next?.NotBefore is { } due && due > clock.UtcNow)
            {
                clock.Advance(due - clock.UtcNow);
            }

            payload = next?.Payload;
        }

        return steps;
    }
}
