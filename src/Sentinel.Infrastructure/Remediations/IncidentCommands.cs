using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Infrastructure.Remediations;

/// <summary>
/// Incident write routes (PL-18): manual create, start or resume the investigation, close. The orchestrator owns the
/// investigation's state changes; these routes only create, enqueue, or apply the human "close" transition, and every
/// state check happens here on the server.
/// </summary>
public sealed class IncidentCommands(
    IDbContextFactory<SentinelDbContext> contexts,
    IncidentQueries queries,
    IJobScheduler jobs,
    IEventPublisher events,
    IClock clock)
{
    /// <summary>States an investigation can no longer start or resume from.</summary>
    public static readonly IReadOnlySet<IncidentState> NotInvestigable = new HashSet<IncidentState>
    {
        IncidentState.Resolved, IncidentState.Closed, IncidentState.Escalated, IncidentState.NeedsHumanInvestigation, IncidentState.RolledBack,
    };

    /// <summary>The only states a human may close from (SRS 6; Detected since PL-24, for false alarms and duplicates).</summary>
    public static readonly IReadOnlySet<IncidentState> Closable = new HashSet<IncidentState>
    {
        IncidentState.Detected, IncidentState.Resolved, IncidentState.Escalated, IncidentState.NeedsHumanInvestigation,
    };

    /// <summary>Creates a Detected incident with the next INC-#### key and publishes IncidentDetected.</summary>
    public async Task<IncidentDetailDto> CreateAsync(CreateIncidentRequest request, CancellationToken ct)
    {
        var id = await CreateCoreAsync(request.ServiceId!.Value, request.Title!.Trim(), request.Severity!.Value, request.Fingerprint, "manual", ct);
        return await queries.GetAsync(id.ToString(), ct);
    }

    /// <summary>Shared with rollback proposals that have no open incident to attach to.</summary>
    internal async Task<Guid> CreateCoreAsync(Guid serviceId, string title, Severity severity, string? fingerprint, string rule, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var serviceName = await db.Services.Where(s => s.Id == serviceId).Select(s => s.Name).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Service", serviceId);
        var incident = new Incident
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Title = title,
            Severity = severity,
            State = IncidentState.Detected,
            Fingerprint = string.IsNullOrWhiteSpace(fingerprint) ? $"{serviceName}:{rule}:{Hash(title)}" : fingerprint.Trim(),
            StartedAt = clock.UtcNow,
        };

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            // Keys are INC-<n>, gap-tolerant but unique: one writer at a time picks the next number.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('sentinel:incident-key'))", token);
            var next = await db.Database.SqlQueryRaw<int>(
                """SELECT coalesce(max(substring("Key" from 5)::int), 1000) + 1 AS "Value" FROM "Incidents" WHERE "Key" ~ '^INC-[0-9]{{1,9}}$'""")
                .SingleAsync(token);
            incident.Key = $"INC-{next}";
            db.Incidents.Add(incident);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        }, ct);

        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = incident.Id,
            Type = IncidentEventTypes.IncidentDetected,
            Payload = JsonSerializer.Serialize(new { incidentId = incident.Id, serviceId, severity = severity.ToString(), rule, triggeringValue = 0 }),
        }, ct);
        return incident.Id;
    }

    /// <summary>Enqueues incident.run. Idempotent per incident (CT-12): while a job is active, its id is returned again.</summary>
    public async Task<AcceptedDto> InvestigateAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await IncidentQueries.ResolveAsync(db, idOrKey, ct);
        var state = await db.Incidents.Where(i => i.Id == id).Select(i => i.State).SingleAsync(ct);
        if (NotInvestigable.Contains(state))
        {
            throw new InvalidStateException($"An incident in {state} cannot be investigated.", state.ToString());
        }

        var jobId = await jobs.EnqueueAsync(JobKinds.IncidentRun, id, null, null, ct);
        return new AcceptedDto(jobId.ToString(), "queued");
    }

    /// <summary>
    /// Closes from <see cref="Closable"/>; anything else is 409. The reason and who closed it go on the timeline. A queued
    /// investigation of a Detected incident finds it closed and does nothing.
    /// </summary>
    public async Task<IncidentDetailDto> CloseAsync(string idOrKey, Guid userId, string? reason, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await IncidentQueries.ResolveAsync(db, idOrKey, ct);
        var from = await db.Incidents.Where(i => i.Id == id).Select(i => i.State).SingleAsync(ct);
        if (!Closable.Contains(from))
        {
            throw new InvalidStateException($"Only Detected, Resolved, Escalated or NeedsHumanInvestigation incidents can be closed; this one is {from}.", from.ToString());
        }

        IncidentTransitions.EnsureAllowed(from, IncidentState.Closed);
        // Conditional update: if the orchestrator moved the incident meanwhile, nothing changes and the caller gets 409.
        var changed = await db.Incidents.Where(i => i.Id == id && i.State == from)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.State, IncidentState.Closed)
                .SetProperty(i => i.ResolvedAt, i => i.ResolvedAt ?? clock.UtcNow)
                .SetProperty(i => i.RowVersion, i => i.RowVersion + 1), ct); // a stale orchestrator copy now loses
        if (changed == 0)
        {
            var now = await db.Incidents.Where(i => i.Id == id).Select(i => i.State).SingleAsync(ct);
            throw new InvalidStateException($"The incident changed to {now} while closing.", now.ToString());
        }

        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = id,
            Type = IncidentEventTypes.IncidentStateChanged,
            Payload = JsonSerializer.Serialize(new
            {
                from = from.ToString(), to = nameof(IncidentState.Closed), userId,
                reason = string.IsNullOrWhiteSpace(reason) ? "closed by an approver" : reason.Trim(),
            }),
        }, ct);
        return await queries.GetAsync(id.ToString(), ct);
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12];
}
