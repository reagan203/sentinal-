using Microsoft.EntityFrameworkCore;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;

namespace Sentinel.Infrastructure.Remediations;

/// <summary>
/// Rollbacks as the API shows them (PL-18, PL-22). Target, environment and dispatch time are shadow columns on
/// Remediations; Dispatched and Completed are derived, because the stored status stays Approved.
/// </summary>
internal static class RollbackReads
{
    public static async Task<Dictionary<Guid, RollbackDto>> LoadAsync(SentinelDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await (
            from r in db.Remediations.AsNoTracking()
            where ids.Contains(r.Id) && r.Kind == RemediationKind.Rollback
            join i in db.Incidents on r.IncidentId equals i.Id
            join d in db.Deployments on EF.Property<Guid?>(r, RemediationConfiguration.RollbackTargetDeploymentIdColumn) equals (Guid?)d.Id
            select new
            {
                r.Id, i.ServiceId, r.IncidentId, r.Status, r.Explanation, r.CreatedAt, d.Version, d.ImageTag,
                Environment = EF.Property<string?>(r, RemediationConfiguration.RollbackEnvironmentColumn),
                DispatchedAt = EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn),
                Arrived = db.Deployments.Any(x => x.EnvironmentId == d.EnvironmentId && x.Type == DeploymentType.Rollback && x.ImageTag == d.ImageTag
                    && x.StartedAt >= EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn)),
            }).ToListAsync(ct);

        return rows.ToDictionary(r => r.Id, r => new RollbackDto(r.Id, r.ServiceId, r.IncidentId, r.Environment ?? "", r.Version, r.ImageTag,
            r.Status switch
            {
                RemediationStatus.Proposed => RollbackStatus.Proposed,
                RemediationStatus.Rejected => RollbackStatus.Rejected,
                RemediationStatus.Superseded => RollbackStatus.Failed,
                _ when r.DispatchedAt is null => RollbackStatus.Approved,
                _ when r.Arrived => RollbackStatus.Completed,
                _ => RollbackStatus.Dispatched,
            }, r.Explanation, r.CreatedAt));
    }
}
