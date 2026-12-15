using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Worker.Jobs;

public sealed partial class DeploymentGuardHandler(
    IDbContextFactory<SentinelDbContext> contexts,
    IDeploymentCatalog depCatalog,
    IDeploymentVerifier depVerifier,
    IRollbackProposer rbProposer,
    IClock clock,
    IOptions<OrchestrationOptions> cfgOpts,
    ILogger<DeploymentGuardHandler> logger) : IJobHandler
{
    public string Kind => DeploymentGuard.depGuardKind;

    public static string Payload(Guid depId) => JsonSerializer.Serialize(new { deploymentId = depId });

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var depId = context.Payload is { } p && p.TryGetProperty("deploymentId", out var v) && v.TryGetGuid(out var g)
            ? g
            : throw new InvalidOperationException("deployment.guard job without a deploymentId.");
        var depFacts = await depCatalog.GetAsync(depId, ct);
        if (depFacts is null) return;

        var depVerdict = await depVerifier.VerifyAsync(depId, ct);
        var tsNow = clock.UtcNow;
        switch (DeploymentGuard.Decide(depVerdict.Result, tsNow, depFacts.DeployedAt, TimeSpan.FromSeconds(cfgOpts.Value.cfgGuardWindowSecs)))
        {
            case GuardDecision.KeepWatching:
                context.Then(Kind, payload: Payload(depId), notBefore: tsNow + DeploymentGuard.durPoll);
                return;
            case GuardDecision.Healthy:
                LogHealthy(logger, depFacts.ServiceName, depFacts.Version);
                return;
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var svcId = await db.Services.AsNoTracking().Where(s => s.Name == depFacts.ServiceName).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        if (svcId is null) return;

        var rbId = await rbProposer.ProposeAsync(svcId.Value, depFacts.Environment,
            $"Deployment guard: {depFacts.ServiceName} {depFacts.Version} unhealthy after deploy ({depVerdict.Reason})", ct);
        LogUnhealthy(logger, depFacts.ServiceName, depFacts.Version, rbId ?? "none");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deployment guard: {Service} {Version} stayed healthy")]
    private static partial void LogHealthy(ILogger logger, string service, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deployment guard: {Service} {Version} unhealthy; rollback proposal {RollbackId}")]
    private static partial void LogUnhealthy(ILogger logger, string service, string version, string rollbackId);
}
