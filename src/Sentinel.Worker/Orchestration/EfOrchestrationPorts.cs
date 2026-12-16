using Microsoft.EntityFrameworkCore;
using Sentinel.Application.Orchestration;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Worker.Orchestration;

public sealed class EfIncidentLocator(IDbContextFactory<SentinelDbContext> contexts) : IIncidentLocator
{
    public async Task<Guid?> FindIncidentIdByRemediationAsync(Guid remediationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Remediations.AsNoTracking().Where(r => r.Id == remediationId).Select(r => (Guid?)r.IncidentId).FirstOrDefaultAsync(ct);
    }
}

/// <summary>
/// Which service and repository an incident is about (PL-24). The repository is the one chosen for the service, or the
/// project's only one. Empty when neither exists: the orchestrator then hands over to a human instead of guessing.
/// </summary>
public sealed class EfServiceDirectory(IDbContextFactory<SentinelDbContext> contexts) : IServiceDirectory
{
    public async Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await db.Services.AsNoTracking().Where(s => s.Id == serviceId)
            .Select(s => new { s.Name, s.ProjectId, s.RepositoryId, s.Delivery, Environments = s.Environments.Select(e => e.Name).ToList() }).FirstOrDefaultAsync(ct)
            ?? throw new Domain.NotFoundException("Service", serviceId);
        var repository = await CatalogQueries.ResolveRepositoryAsync(db, service.ProjectId, service.RepositoryId, ct);
        return new ServiceContext(service.Name, repository?.ToString() ?? string.Empty, service.Environments, service.Delivery);
    }
}
