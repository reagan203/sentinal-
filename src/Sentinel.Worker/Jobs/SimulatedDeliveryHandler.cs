using Sentinel.Domain.Entities;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;
using Sentinel.Infrastructure.Pipeline;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// Fake mode's GitHub (Pipeline=Fake): after <see cref="SimulatedPipelineGateway"/> opens a fix PR, this job chain
/// produces what the real repo would, through the same code the webhooks and cd.yml reach: the service's CI workflow runs
/// on the branch, the PR merges, its deployment workflow deploys staging and reports it (POST /deployments), the verify-staging gate
/// waits for the verifier, the production job waits for its reviewer, then deploys and reports production. A
/// dispatched rollback reports the rollback deployment. Sentinel:Fakes:Pipeline:FailDeploymentTo makes a deployment fail
/// first, and RerunAfter re-runs it. Every wait is a job with NotBefore (no Task.Delay).
/// </summary>
public sealed partial class SimulatedDeliveryHandler(
    PipelineEventProcessor processor,
    DeploymentService deployments,
    SimulatedPipelineGateway gateway,
    IDeploymentVerifier verifier,
    IDbContextFactory<SentinelDbContext> contexts,
    IClock clock,
    IOptions<SimulatedPipelineOptions> simulation,
    IOptions<OrchestrationOptions> orchestration,
    ILogger<SimulatedDeliveryHandler> logger) : IJobHandler
{
    public const string JobKind = "pipeline.simulate";

    /// <summary>How long ci-queued waits for the orchestrator to store the fix branch before giving up.</summary>
    private const int LinkAttempts = 30;

    /// <summary>Between two looks for that branch; the orchestrator stores it right after the PR opens.</summary>
    internal static readonly TimeSpan LinkRetry = TimeSpan.FromSeconds(1);

    public string Kind => JobKind;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var state = context.Payload is { } p ? JsonNode.Parse(p.GetRawText())!.AsObject() : throw new InvalidOperationException("pipeline.simulate job without a payload.");
        var step = state["step"]!.GetValue<string>();
        var now = clock.UtcNow;
        var o = simulation.Value;

        switch (step)
        {
            case Steps.CiQueued:
                if (!await BranchLinkedAsync(Text(state, "branch"), ct))
                {
                    var tries = state["linkTries"]?.GetValue<int>() ?? 0;
                    if (tries >= LinkAttempts)
                    {
                        LogNoRemediation(logger, Text(state, "branch"));
                        return;
                    }

                    state["linkTries"] = tries + 1;
                    Next(context, state, Steps.CiQueued, now + LinkRetry);
                    return;
                }

                if (!await LoadServiceAsync(state, ct))
                {
                    LogNoWorkflows(logger, Text(state, "incidentKey"));
                    return;
                }

                await CiAsync(state, PipelineRunStatus.Queued, null, now, ct);
                Next(context, state, Steps.CiRunning, now + o.QueuedFor);
                return;

            case Steps.CiRunning:
                await CiAsync(state, PipelineRunStatus.InProgress, null, now, ct);
                Next(context, state, Steps.CiCompleted, now + o.RunningFor);
                return;

            case Steps.CiCompleted:
                await CiAsync(state, PipelineRunStatus.Completed, PipelineConclusion.Success, now, ct);
                if (!o.AutoMerge)
                {
                    return; // a person merges; nothing in fake mode reports that yet
                }

                var mergeSha = Sha1Hex($"merge:{Text(state, "branch")}:{Text(state, "headSha")}");
                var merged = await processor.ApplyMergeAsync(new PullRequestMerged($"sim:merge:{state["prNumber"]}", state["prNumber"]!.GetValue<int>(),
                    Text(state, "prUrl"), Text(state, "branch"), mergeSha, now), ct);
                if (!merged)
                {
                    LogNoRemediation(logger, Text(state, "branch"));
                    return;
                }

                state["mergeSha"] = mergeSha;
                state["cdRunId"] = gateway.StartRun(Text(state, "cdWorkflow"));
                Next(context, state, Steps.CdStaging, now + o.QueuedFor);
                return;

            case Steps.CdStaging:
                await CdAsync(state, null, PipelineRunStatus.InProgress, null, now, ct);
                if (await FailsAsync(context, state, orchestration.Value.cfgStagingEnvironment, orchestration.Value.cfgStagingEnvironment, now, ct))
                {
                    return;
                }

                var staging = await ReportAsync(state, orchestration.Value.cfgStagingEnvironment, ct);
                await CdAsync(state, orchestration.Value.cfgStagingEnvironment, PipelineRunStatus.Completed, PipelineConclusion.Success, now, ct);
                state["stagingDeploymentId"] = staging.ToString();
                state["gateSince"] = now.ToString("O", CultureInfo.InvariantCulture);
                Next(context, state, Steps.CdGate, now + o.GatePollEvery);
                return;

            case Steps.CdGate:
                var verdict = await verifier.VerifyAsync(Guid.Parse(Text(state, "stagingDeploymentId")), ct);
                var waited = now - DateTimeOffset.Parse(Text(state, "gateSince"), CultureInfo.InvariantCulture);
                if (verdict.Result is VerificationResultKind.Pending or VerificationResultKind.Inconclusive && waited < o.GateTimeout)
                {
                    Next(context, state, Steps.CdGate, now + o.GatePollEvery);
                    return;
                }

                if (verdict.Result != VerificationResultKind.Passed)
                {
                    await CdAsync(state, "verify-staging", PipelineRunStatus.Completed, PipelineConclusion.Failure, now, ct);
                    await CdAsync(state, null, PipelineRunStatus.Completed, PipelineConclusion.Failure, now, ct);
                    LogGateFailed(logger, Text(state, "incidentKey"), verdict.Result.ToString());
                    return;
                }

                await CdAsync(state, "verify-staging", PipelineRunStatus.Completed, PipelineConclusion.Success, now, ct);
                // Waiting on the production Environment reviewer: GitHub reports the job queued, action required.
                await CdAsync(state, orchestration.Value.cfgProductionJob, PipelineRunStatus.Queued, PipelineConclusion.ActionRequired, now, ct);
                Next(context, state, Steps.CdProduction, now + o.ProductionApprovalAfter);
                return;

            case Steps.CdProduction:
                var job = orchestration.Value.cfgProductionJob;
                await CdAsync(state, null, PipelineRunStatus.InProgress, null, now, ct); // news only when this is a re-run
                await CdAsync(state, job, PipelineRunStatus.InProgress, null, now, ct);
                if (await FailsAsync(context, state, orchestration.Value.cfgProductionEnvironment, job, now, ct))
                {
                    return;
                }

                await ReportAsync(state, orchestration.Value.cfgProductionEnvironment, ct);
                await CdAsync(state, job, PipelineRunStatus.Completed, PipelineConclusion.Success, now, ct);
                await CdAsync(state, null, PipelineRunStatus.Completed, PipelineConclusion.Success, now, ct);
                LogDelivered(logger, Text(state, "incidentKey"), Text(state, "version"));
                return;

            case Steps.Rollback:
                await ReportRollbackAsync(state, ct);
                return;

            default:
                throw new InvalidOperationException($"Unknown pipeline.simulate step '{step}'.");
        }
    }

    /// <summary>The first step after a fix PR opened.</summary>
    public static JsonElement PullRequestPayload(PullRequestInfo pr, string incidentKey, long ciRunId) => Payload(new JsonObject
    {
        ["step"] = Steps.CiQueued, ["incidentKey"] = incidentKey, ["branch"] = pr.Branch, ["prNumber"] = pr.Number,
        ["prUrl"] = pr.Url, ["headSha"] = pr.HeadSha, ["ciRunId"] = ciRunId,
    });

    /// <summary>The single step after a rollback was dispatched.</summary>
    public static JsonElement RollbackPayload(IReadOnlyDictionary<string, string> inputs, long runId) => Payload(new JsonObject
    {
        ["step"] = Steps.Rollback, ["runId"] = runId,
        ["imageTag"] = inputs.GetValueOrDefault("image_tag"), ["environment"] = inputs.GetValueOrDefault("environment") ?? EnvironmentNames.Production,
        ["idempotencyKey"] = inputs.GetValueOrDefault("idempotency_key"),
    });

    /// <summary>The first deployment to <see cref="SimulatedPipelineOptions.FailDeploymentTo"/> fails; a later re-run is attempt 2.</summary>
    private async Task<bool> FailsAsync(JobContext context, JsonObject state, string environment, string job, DateTimeOffset now, CancellationToken ct)
    {
        if (Attempt(state) > 1 || !string.Equals(simulation.Value.FailDeploymentTo, environment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await CdAsync(state, job, PipelineRunStatus.Completed, PipelineConclusion.Failure, now, ct);
        await CdAsync(state, null, PipelineRunStatus.Completed, PipelineConclusion.Failure, now, ct);
        LogDeploymentFailed(logger, Text(state, "incidentKey"), environment);
        if (simulation.Value.RerunAfter > TimeSpan.Zero)
        {
            state["attempt"] = 2;
            Next(context, state, Text(state, "step"), now + simulation.Value.RerunAfter);
        }

        return true;
    }

    private static int Attempt(JsonObject state) => state["attempt"]?.GetValue<int>() ?? 1;

    /// <summary>Puts the service's name and workflows into the chain. False when the service has no workflows set.</summary>
    private async Task<bool> LoadServiceAsync(JsonObject state, CancellationToken ct)
    {
        var branch = Text(state, "branch");
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await db.Remediations.AsNoTracking().Where(r => r.BranchName == branch)
            .Join(db.Incidents, r => r.IncidentId, i => i.Id, (r, i) => i.ServiceId)
            .Join(db.Services, id => id, s => s.Id, (id, s) => new { s.Name, s.Delivery.CiWorkflow, s.Delivery.CdWorkflow })
            .FirstAsync(ct);
        (state["service"], state["ciWorkflow"], state["cdWorkflow"]) = (service.Name, service.CiWorkflow, service.CdWorkflow);
        return service.CiWorkflow is not null && service.CdWorkflow is not null;
    }

    private async Task CiAsync(JsonObject state, PipelineRunStatus status, PipelineConclusion? conclusion, DateTimeOffset at, CancellationToken ct)
    {
        var run = state["ciRunId"]!.GetValue<long>();
        await processor.ApplyAsync(new PipelineObservation($"sim:{run}:-:{status}:{conclusion}", run, Text(state, "ciWorkflow"), null,
            status, conclusion, RunUrl(run), Text(state, "branch"), Text(state, "headSha"), at), ct);
    }

    private async Task CdAsync(JsonObject state, string? job, PipelineRunStatus status, PipelineConclusion? conclusion, DateTimeOffset at, CancellationToken ct)
    {
        var run = state["cdRunId"]!.GetValue<long>();
        await processor.ApplyAsync(new PipelineObservation($"sim:{run}:{Attempt(state)}:{job ?? "-"}:{status}:{conclusion}", run, Text(state, "cdWorkflow"), job,
            status, conclusion, RunUrl(run), Repository.UsualBranch, Text(state, "mergeSha"), at, null, Attempt(state)), ct);
    }

    /// <summary>What cd.yml posts after a deploy and its smoke test: same version and image in both environments.</summary>
    private async Task<Guid> ReportAsync(JsonObject state, string environment, CancellationToken ct)
    {
        var mergeSha = Text(state, "mergeSha");
        await using var db = await contexts.CreateDbContextAsync(ct);
        var fix = await db.Remediations.AsNoTracking()
            .Where(r => EF.Property<string?>(r, RemediationConfiguration.MergeCommitShaColumn) == mergeSha)
            .Join(db.Incidents, r => r.IncidentId, i => i.Id, (r, i) => new { r.Id, i.ServiceId })
            .FirstAsync(ct);

        if (state["version"] is null)
        {
            var current = await db.Deployments.AsNoTracking()
                .Where(d => d.ServiceId == fix.ServiceId && d.Status == DeploymentStatus.Succeeded)
                .OrderByDescending(d => d.StartedAt).Select(d => d.Version).FirstOrDefaultAsync(ct);
            state["version"] = NextPatch(current);
        }

        var version = Text(state, "version");
        var image = $"ghcr.io/{simulation.Value.Owner}/{Text(state, "service")}:{version}-{mergeSha[..7]}";
        var recorded = await deployments.RecordAsync(new DeploymentReport(fix.ServiceId.ToString(), environment, version, mergeSha, image,
            DeploymentType.Fix, state["cdRunId"]!.GetValue<long>(), fix.Id), DeploymentService.PipelineActor, ct);
        return recorded.Deployment.Id;
    }

    /// <summary>What rollback.yml posts: the target's own version, commit and image, linked to the rollback remediation.</summary>
    private async Task ReportRollbackAsync(JsonObject state, CancellationToken ct)
    {
        var key = state["idempotencyKey"]?.GetValue<string>();
        var tag = state["imageTag"]?.GetValue<string>();
        if (key is null || !key.StartsWith(GitHubPayloadParser.RollbackKeyPrefix, StringComparison.Ordinal) || !Guid.TryParse(key[GitHubPayloadParser.RollbackKeyPrefix.Length..], out var rollbackId) || string.IsNullOrEmpty(tag))
        {
            LogRollbackSkipped(logger, key ?? "-");
            return;
        }

        var environment = Text(state, "environment");
        await using var db = await contexts.CreateDbContextAsync(ct);
        var serviceId = await db.Remediations.AsNoTracking().Where(r => r.Id == rollbackId)
            .Join(db.Incidents, r => r.IncidentId, i => i.Id, (r, i) => (Guid?)i.ServiceId).FirstOrDefaultAsync(ct);
        var target = await db.Deployments.AsNoTracking().Where(d => d.ServiceId == serviceId)
            .Join(db.Environments, d => d.EnvironmentId, e => e.Id, (d, e) => new { d, e.Name })
            .Where(x => x.Name == environment && (x.d.ImageTag == tag || x.d.ImageTag.EndsWith(":" + tag)))
            .OrderByDescending(x => x.d.StartedAt).Select(x => x.d).FirstOrDefaultAsync(ct);
        if (target is null)
        {
            LogRollbackSkipped(logger, key);
            return;
        }

        await deployments.RecordAsync(new DeploymentReport(target.ServiceId.ToString(), environment, target.Version, target.CommitSha, target.ImageTag,
            DeploymentType.Rollback, state["runId"]!.GetValue<long>(), rollbackId), DeploymentService.PipelineActor, ct);
    }

    private async Task<bool> BranchLinkedAsync(string branch, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Remediations.AsNoTracking().AnyAsync(r => r.BranchName == branch, ct);
    }

    internal static string NextPatch(string? current)
    {
        var parts = (current ?? string.Empty).Split('-', 2)[0].Split('.');
        return parts.Length == 3 && parts.All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            ? $"{parts[0]}.{parts[1]}.{int.Parse(parts[2], CultureInfo.InvariantCulture) + 1}"
            : "1.0.1";
    }

    private static void Next(JobContext context, JsonObject state, string step, DateTimeOffset notBefore)
    {
        state["step"] = step;
        context.Then(JobKind, payload: state.ToJsonString(), notBefore: notBefore);
    }

    private string RunUrl(long run) => simulation.Value.RunUrl(run);

    private static string Text(JsonObject state, string name) =>
        state[name]?.GetValue<string>() ?? throw new InvalidOperationException($"pipeline.simulate payload has no {name}.");

    private static string Sha1Hex(string text) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(text)));

    private static JsonElement Payload(JsonObject node)
    {
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static class Steps
    {
        public const string CiQueued = "ci-queued";
        public const string CiRunning = "ci-running";
        public const string CiCompleted = "ci-completed";
        public const string CdStaging = "cd-staging";
        public const string CdGate = "cd-gate";
        public const string CdProduction = "cd-production";
        public const string Rollback = "rollback";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Simulated pipeline: no remediation owns branch {Branch}; stopping")]
    private static partial void LogNoRemediation(ILogger logger, string branch);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Simulated pipeline: the service of {IncidentKey} names no CI and deployment workflow; stopping")]
    private static partial void LogNoWorkflows(ILogger logger, string incidentKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Simulated pipeline: {IncidentKey} deployment to {Environment} failed, as configured")]
    private static partial void LogDeploymentFailed(ILogger logger, string incidentKey, string environment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Simulated pipeline: verify-staging gate for {IncidentKey} ended {Result}; production not deployed")]
    private static partial void LogGateFailed(ILogger logger, string incidentKey, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "Simulated pipeline: {IncidentKey} fix {Version} deployed to staging and production")]
    private static partial void LogDelivered(ILogger logger, string incidentKey, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Simulated pipeline: rollback {Key} has no known target image; nothing reported")]
    private static partial void LogRollbackSkipped(ILogger logger, string key);
}

/// <summary>Starts <see cref="SimulatedDeliveryHandler"/> chains. Registered in the worker only when Pipeline=Fake.</summary>
public sealed class JobPipelineSimulation(IJobScheduler jobs, IClock clock, IOptions<SimulatedPipelineOptions> options) : IPipelineSimulation
{
    // A second later: the orchestrator stores the fix branch right after OpenPullRequestAsync returns.
    public Task PullRequestOpenedAsync(PullRequestInfo pr, string incidentKey, long ciRunId, CancellationToken ct) =>
        jobs.EnqueueAsync(SimulatedDeliveryHandler.JobKind, null, SimulatedDeliveryHandler.PullRequestPayload(pr, incidentKey, ciRunId),
            clock.UtcNow + SimulatedDeliveryHandler.LinkRetry, ct);

    public async Task WorkflowDispatchedAsync(string workflow, IReadOnlyDictionary<string, string> inputs, long runId, CancellationToken ct)
    {
        // Rollbacks are the only workflows Sentinel dispatches; their key says so, whatever the file is called.
        if (inputs.GetValueOrDefault("idempotency_key")?.StartsWith(GitHubPayloadParser.RollbackKeyPrefix, StringComparison.Ordinal) == true)
        {
            await jobs.EnqueueAsync(SimulatedDeliveryHandler.JobKind, null, SimulatedDeliveryHandler.RollbackPayload(inputs, runId),
                clock.UtcNow + options.Value.RollbackTakes, ct);
        }
    }
}
