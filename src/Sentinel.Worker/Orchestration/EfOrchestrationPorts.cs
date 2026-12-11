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
        var row = await Rows(db).Where(f => f.Id == deploymentId).FirstOrDefaultAsync(ct);
        return row?.ToFacts();
    }

    public async Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await Rows(db).Where(f => f.IncidentId == incidentId && f.Environment == environment)
            .OrderByDescending(f => f.DeployedAt).FirstOrDefaultAsync(ct);
        return row?.ToFacts();
    }

    // Filter and sort on a member-init projection, then build the record in memory: EF cannot translate a Where on
    // the members of a positional record created in the projection (every deployment.recorded job died on it).
    private static IQueryable<Row> Rows(SentinelDbContext db) =>
        from d in db.Deployments.AsNoTracking()
        join e in db.Environments on d.EnvironmentId equals e.Id
        join s in db.Services on d.ServiceId equals s.Id
        join r in db.Remediations on EF.Property<Guid?>(d, DeploymentConfiguration.RemediationIdColumn) equals (Guid?)r.Id into links
        from r in links.DefaultIfEmpty()
        select new Row
        {
            Id = d.Id, IncidentId = r == null ? null : (Guid?)r.IncidentId, Service = s.Name, Environment = e.Name,
            Version = d.Version, Type = d.Type, DeployedAt = d.StartedAt,
        };

    private sealed class Row
    {
        public Guid Id { get; init; }
        public Guid? IncidentId { get; init; }
        public string Service { get; init; } = string.Empty;
        public string Environment { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        public Domain.DeploymentType Type { get; init; }
        public DateTimeOffset DeployedAt { get; init; }

        public DeploymentFacts ToFacts() => new(Id, IncidentId, Service, Environment, Version, Type, DeployedAt);
    }
}
