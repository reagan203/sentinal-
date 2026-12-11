using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>
/// IIncidentStore on EF Core and Postgres (PL-04). Same observable behaviour as InMemoryIncidentStore:
/// optimistic concurrency on Incidents.Version (deep-end O2 fencing: a stale writer always loses), append-only
/// evidence, and findings that may only cite evidence of the same incident. LastSequence belongs to the event
/// publisher (deep-end O3): a save never writes it, and a published event never makes a loaded copy stale.
/// </summary>
public sealed class EfIncidentStore(IDbContextFactory<SentinelDbContext> contexts) : IIncidentStore
{
    public async Task<Incident?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var incident = await Aggregate(db).AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (incident is not null)
        {
            Normalise(incident);
        }

        return incident;
    }

    public async Task SaveAsync(Incident incident, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(incident);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var strategy = db.Database.CreateExecutionStrategy();
        var merged = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await SaveCoreAsync(db, incident, ct);
            await tx.CommitAsync(ct);
            return result;
        });

        incident.RowVersion = merged.RowVersion;
        incident.Evidence = merged.Evidence;
    }

    public async Task AppendEvidenceAsync(Guid incidentId, IReadOnlyList<EvidenceItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.Incidents.AnyAsync(i => i.Id == incidentId, ct))
        {
            throw new NotFoundException("Incident", incidentId);
        }

        // Insert-only; an id that already exists is skipped, never updated (the trigger would reject it anyway).
        foreach (var item in items.DistinctBy(i => i.Id))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Evidence" ("Id", "IncidentId", "Type", "Source", "ToolCallId", "Content", "ObservedAt")
                VALUES ({item.Id}, {incidentId}, {item.Type.ToString()}, {item.Source}, {item.ToolCallId}, CAST({item.Content} AS jsonb), {item.ObservedAt.ToUniversalTime()})
                ON CONFLICT ("Id") DO NOTHING
                """, ct);
        }
    }

    private static async Task<(uint RowVersion, List<EvidenceItem> Evidence)> SaveCoreAsync(SentinelDbContext db, Incident incoming, CancellationToken ct)
    {
        var tracked = await Aggregate(db).SingleOrDefaultAsync(i => i.Id == incoming.Id, ct);
        if (tracked is null)
        {
            if (incoming.RowVersion != 0)
            {
                throw Stale(incoming.Id, incoming.RowVersion, "the incident no longer exists");
            }

            var evidenceIds = incoming.Evidence.Select(e => e.Id).ToHashSet();
            EnsureFindingsCiteKnownEvidence(incoming, evidenceIds);
            var copy = Detach(incoming);
            copy.RowVersion = 1;
            db.Incidents.Add(copy);
            await SaveChangesMappedAsync(db, incoming, ct);
            return (copy.RowVersion, copy.Evidence.ToList());
        }

        if (tracked.RowVersion != incoming.RowVersion)
        {
            throw Stale(incoming.Id, incoming.RowVersion, $"current {tracked.RowVersion}");
        }

        // Evidence: existing rows must be unchanged, new rows are inserted.
        var existing = tracked.Evidence.ToDictionary(e => e.Id);
        foreach (var item in incoming.Evidence)
        {
            if (existing.TryGetValue(item.Id, out var stored))
            {
                if (!SameEvidence(stored, item))
                {
                    throw new InvalidOperationException($"Evidence is append-only: evidence {item.Id} cannot be changed after save.");
                }

                continue;
            }

            // db.Add, not just the navigation: a new entity with its key already set would otherwise be taken for an
            // existing row and sent as an UPDATE that matches nothing (evidence added on a later save).
            var added = CopyEvidence(item, incoming.Id);
            tracked.Evidence.Add(added);
            db.Add(added);
            existing[added.Id] = added;
        }

        // Findings may cite any evidence of this incident, stored or new in this save.
        var cited = incoming.Findings.SelectMany(f => f.EvidenceIds).Distinct().ToArray();
        var known = cited.Length == 0
            ? []
            : (await db.Evidence.Where(e => e.IncidentId == incoming.Id && cited.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
        known.UnionWith(existing.Keys);
        EnsureFindingsCiteKnownEvidence(incoming, known);

        db.Entry(tracked).CurrentValues.SetValues(incoming);
        SyncChildren(db, tracked.Findings, incoming.Findings, f => f.Id, null);
        SyncChildren(db, tracked.Investigations, incoming.Investigations, i => i.Id,
            (t, s) => SyncChildren(db, t.AgentRuns, s.AgentRuns, r => r.Id, null));
        SyncChildren(db, tracked.Remediations, incoming.Remediations, r => r.Id, (t, s) =>
        {
            SyncChildren(db, t.ValidationRuns, s.ValidationRuns, v => v.Id, null);
            SyncChildren(db, t.Approvals, s.Approvals, a => a.Id, null);
        });

        // Always issue UPDATE ... SET "Version" = @loaded + 1 WHERE "Version" = @loaded, even when only children
        // changed: that is the fencing check. LastSequence keeps the stored value (the caller's copy may be behind).
        var entry = db.Entry(tracked);
        entry.Property(i => i.RowVersion).OriginalValue = incoming.RowVersion;
        entry.Property(i => i.RowVersion).CurrentValue = incoming.RowVersion + 1;
        entry.Property(i => i.LastSequence).CurrentValue = entry.Property(i => i.LastSequence).OriginalValue;
        entry.Property(i => i.LastSequence).IsModified = false;
        await SaveChangesMappedAsync(db, incoming, ct);
        return (tracked.RowVersion, Order(tracked.Evidence).Select(e => CopyEvidence(e, incoming.Id)).ToList());
    }

    private static async Task SaveChangesMappedAsync(SentinelDbContext db, Incident incident, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyException($"Incident {incident.Id} was modified by another writer (version {incident.RowVersion}).", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_Incidents" })
        {
            throw new ConcurrencyException($"Incident {incident.Id} was created by another writer.", ex);
        }
    }

    private static void SyncChildren<T>(SentinelDbContext db, List<T> tracked, List<T> incoming, Func<T, Guid> key, Action<T, T>? nested)
        where T : class
    {
        var byId = tracked.ToDictionary(key);
        var keep = new HashSet<Guid>();
        foreach (var item in incoming)
        {
            var id = key(item);
            keep.Add(id);
            if (byId.TryGetValue(id, out var current))
            {
                db.Entry(current).CurrentValues.SetValues(item);
                nested?.Invoke(current, item);
            }
            else
            {
                // New child: add it with its own children (the whole subgraph is new).
                tracked.Add(item);
                db.Add(item);
            }
        }

        foreach (var gone in tracked.Where(t => !keep.Contains(key(t))).ToList())
        {
            tracked.Remove(gone);
            db.Remove(gone);
        }
    }

    private static void EnsureFindingsCiteKnownEvidence(Incident incident, HashSet<Guid> known)
    {
        var missing = incident.Findings.SelectMany(f => f.EvidenceIds).Where(id => !known.Contains(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            throw new UnknownEvidenceException(incident.Id, missing);
        }
    }

    private static IQueryable<Incident> Aggregate(SentinelDbContext db) =>
        db.Incidents
            .Include(i => i.Evidence)
            .Include(i => i.Findings)
            .Include(i => i.Investigations).ThenInclude(v => v.AgentRuns)
            .Include(i => i.Remediations).ThenInclude(r => r.ValidationRuns)
            .Include(i => i.Remediations).ThenInclude(r => r.Approvals)
            .AsSplitQuery();

    /// <summary>Stable ordering for loaded children (Postgres returns rows in no particular order).</summary>
    private static void Normalise(Incident incident)
    {
        incident.Evidence = Order(incident.Evidence).ToList();
        incident.Findings = incident.Findings.OrderBy(f => f.Kind).ThenBy(f => f.Id).ToList();
        incident.Investigations = incident.Investigations.OrderBy(i => i.StartedAt).ThenBy(i => i.Id).ToList();
        foreach (var investigation in incident.Investigations)
        {
            investigation.AgentRuns = investigation.AgentRuns.OrderBy(r => r.StartedAt).ThenBy(r => r.Id).ToList();
        }

        incident.Remediations = incident.Remediations.OrderBy(r => r.Attempt).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToList();
        foreach (var remediation in incident.Remediations)
        {
            remediation.ValidationRuns = remediation.ValidationRuns.OrderBy(v => v.ExecutedAt).ThenBy(v => v.Id).ToList();
            remediation.Approvals = remediation.Approvals.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToList();
        }
    }

    private static IEnumerable<EvidenceItem> Order(IEnumerable<EvidenceItem> evidence) =>
        evidence.OrderBy(e => e.ObservedAt).ThenBy(e => e.Id);

    /// <summary>A shallow copy of the incident row with copies of the child lists, so the caller's instance is never tracked.</summary>
    private static Incident Detach(Incident source)
    {
        var copy = new Incident
        {
            Id = source.Id, Key = source.Key, ServiceId = source.ServiceId, Title = source.Title, Severity = source.Severity,
            State = source.State, Fingerprint = source.Fingerprint, StartedAt = source.StartedAt, ResolvedAt = source.ResolvedAt,
            LastSequence = source.LastSequence, WorkflowVersion = source.WorkflowVersion,
            Evidence = source.Evidence.Select(e => CopyEvidence(e, source.Id)).ToList(),
            Findings = source.Findings.ToList(),
            Investigations = source.Investigations.ToList(),
            Remediations = source.Remediations.ToList(),
        };
        return copy;
    }

    private static EvidenceItem CopyEvidence(EvidenceItem e, Guid incidentId) =>
        new(e.Id, incidentId, e.Type, e.Source, e.ToolCallId, e.Content, e.ObservedAt);

    /// <summary>jsonb normalises whitespace and key order, so content is compared as JSON, not as text.</summary>
    private static bool SameEvidence(EvidenceItem a, EvidenceItem b) =>
        a.IncidentId == b.IncidentId && a.Type == b.Type && a.Source == b.Source && a.ToolCallId == b.ToolCallId &&
        a.ObservedAt == b.ObservedAt && JsonNode.DeepEquals(JsonNode.Parse(a.Content), JsonNode.Parse(b.Content));

    private static ConcurrencyException Stale(Guid id, uint version, string detail) =>
        new($"Incident {id} was modified by another writer (version {version}, {detail}).");
}
