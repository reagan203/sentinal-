using Microsoft.EntityFrameworkCore;
using Sentinel.Application.Orchestration;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;

namespace Sentinel.Worker.Orchestration;

public sealed class EfIncidentLocator(IDbContextFactory<SentinelDbContext> contexts) : IIncidentLocator
{
    public async Task<Guid?> FindIncidentIdByRemediationAsync(Guid remediationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Remediations.AsNoTracking().Where(r => r.Id == remediationId).Select(r => (Guid?)r.IncidentId).FirstOrDefaultAsync(ct);
    }
}

public sealed class EfDeploymentCatalog(IDbContextFactory<SentinelDbContext> contexts) : IDeploymentCatalog
{
    public async Task<DeploymentFacts?> GetAsync(Guid deploymentId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await Facts(db).Where(f => f.Id == deploymentId).FirstOrDefaultAsync(ct);
    }

    public async Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await Facts(db).Where(f => f.IncidentId == incidentId && f.Environment == environment)
            .OrderByDescending(f => f.DeployedAt).FirstOrDefaultAsync(ct);
    }

    private static IQueryable<DeploymentFacts> Facts(SentinelDbContext db) =>
        from d in db.Deployments.AsNoTracking()
        join e in db.Environments on d.EnvironmentId equals e.Id
        join s in db.Services on d.ServiceId equals s.Id
        join r in db.Remediations on EF.Property<Guid?>(d, DeploymentConfiguration.RemediationIdColumn) equals (Guid?)r.Id into links
        from r in links.DefaultIfEmpty()
        select new DeploymentFacts(d.Id, r == null ? null : (Guid?)r.IncidentId, s.Name, e.Name, d.Version, d.Type, d.StartedAt);
}
