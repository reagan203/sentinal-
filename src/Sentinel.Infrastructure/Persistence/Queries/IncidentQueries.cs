using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Infrastructure.Persistence.Queries;

/// <summary>GET /incidents filters; they combine with AND, several states with OR.</summary>
public sealed record IncidentFilter(IReadOnlyCollection<IncidentState> States, Severity? Severity = null, Guid? ServiceId = null, string? Text = null);

/// <summary>Read side of incidents and remediations (PL-05). Incident routes accept the uuid or the key (INC-1042).</summary>
public sealed class IncidentQueries(IDbContextFactory<SentinelDbContext> contexts)
{
    /// <summary>The newest incidents in the overview.</summary>
    public const int RecentIncidents = 5;

    /// <summary>Counted by the database, so it costs the same to send for ten incidents and for a hundred thousand.</summary>
    public async Task<IncidentOverviewDto> OverviewAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            // One snapshot for both reads: an incident is never in the list but missing from the counts.
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
            var counts = await db.Incidents.AsNoTracking()
                .GroupBy(i => new { i.State, i.Severity })
                .Select(g => new { g.Key.State, g.Key.Severity, Count = g.LongCount() })
                .ToListAsync(token);
            var recent = await Summaries(db, db.Incidents.AsNoTracking()
                .OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Key).Take(RecentIncidents)).ToListAsync(token);
            return new IncidentOverviewDto(
                [.. counts.OrderBy(c => c.State).ThenBy(c => c.Severity).Select(c => new IncidentCountDto(c.State, c.Severity, c.Count))],
                recent);
        }, ct);
    }

    private static IQueryable<IncidentSummaryDto> Summaries(SentinelDbContext db, IQueryable<Incident> incidents) =>
        incidents.Join(db.Services, i => i.ServiceId, sv => sv.Id, (i, sv) =>
            new IncidentSummaryDto(i.Id, i.Key, i.ServiceId, sv.Name, i.Title, i.Severity, i.State, i.StartedAt, i.ResolvedAt));

    public async Task<Paged<IncidentSummaryDto>> ListAsync(IncidentFilter filter, int page, int pageSize, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var query = db.Incidents.AsNoTracking();
        if (filter.States.Count > 0)
        {
            var states = filter.States.ToArray();
            query = query.Where(i => states.Contains(i.State));
        }

        if (filter.ServiceId is { } serviceId)
        {
            query = query.Where(i => i.ServiceId == serviceId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            // %, _ and \ are ordinary characters in a search box.
            var text = filter.Text.Trim().Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
            var pattern = $"%{text}%";
            query = query.Where(i => EF.Functions.ILike(i.Title, pattern, @"\") || EF.Functions.ILike(i.Key, pattern, @"\"));
        }

        if (filter.Severity is { } sev)
        {
            query = query.Where(i => i.Severity == sev);
        }

        var total = await query.LongCountAsync(ct);
        var items = await Summaries(db, query
            .OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Key)
            .Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    public async Task<IncidentDetailDto> GetAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        return await db.Incidents.AsNoTracking().Where(i => i.Id == id)
            .Join(db.Services, i => i.ServiceId, sv => sv.Id, (i, sv) => new IncidentDetailDto(
                i.Id, i.Key, i.ServiceId, sv.Name, i.Title, i.Severity, i.State, i.Fingerprint, i.StartedAt, i.ResolvedAt,
                i.LastSequence, i.WorkflowVersion, i.Evidence.Count, i.Findings.Count))
            .SingleAsync(ct);
    }

    public async Task<IReadOnlyList<IncidentEventDto>> TimelineAsync(string idOrKey, long afterSequence, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        var key = await db.Incidents.Where(i => i.Id == id).Select(i => i.Key).SingleAsync(ct);
        var rows = await db.IncidentEvents.AsNoTracking().Where(e => e.IncidentId == id && e.Sequence > afterSequence)
            .OrderBy(e => e.Sequence).ToListAsync(ct);
        return rows.Select(e => new IncidentEventDto(e.IncidentId, key, e.Sequence, e.Type, e.CreatedAt, JsonText.Parse(e.Payload))).ToList();
    }

    public async Task<IReadOnlyList<EvidenceDto>> EvidenceAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        var rows = await db.Evidence.AsNoTracking().Where(e => e.IncidentId == id).OrderBy(e => e.ObservedAt).ThenBy(e => e.Id).ToListAsync(ct);
        return rows.Select(e => new EvidenceDto(e.Id, e.IncidentId, e.Type, e.Source, e.ToolCallId, JsonText.Parse(e.Content), e.ObservedAt)).ToList();
    }

    public async Task<IReadOnlyList<FindingDto>> FindingsAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        return await db.Findings.AsNoTracking().Where(f => f.IncidentId == id)
            .OrderBy(f => f.Kind).ThenByDescending(f => f.Confidence)
            .Select(f => new FindingDto(f.Id, f.IncidentId, f.AgentRunId, f.Kind, f.Description, f.Confidence, f.Disproof, f.EvidenceIds))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AgentRunDto>> AgentRunsAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        return await db.AgentRuns.AsNoTracking()
            .Join(db.Investigations.Where(v => v.IncidentId == id), r => r.InvestigationId, v => v.Id, (r, _) => r)
            .OrderBy(r => r.StartedAt)
            .Select(r => new AgentRunDto(r.Id, r.InvestigationId, r.Agent, r.Status, r.Model, r.InputTokens, r.OutputTokens, r.DurationMs, r.StartedAt))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RemediationDto>> RemediationsAsync(string idOrKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = await ResolveAsync(db, idOrKey, ct);
        var rows = await db.Remediations.AsNoTracking().Where(r => r.IncidentId == id).OrderBy(r => r.Attempt).ThenBy(r => r.CreatedAt).ToListAsync(ct);
        var rollbacks = await RollbackReads.LoadAsync(db, rows.Where(r => r.Kind == RemediationKind.Rollback).Select(r => r.Id).ToList(), ct);
        return rows.Select(r => ToDto(r, rollbacks.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<RemediationDto> RemediationAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Remediations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Remediation", id);
        var rollbacks = row.Kind == RemediationKind.Rollback ? await RollbackReads.LoadAsync(db, [id], ct) : [];
        return ToDto(row, rollbacks.GetValueOrDefault(id));
    }

    public async Task<string> DiffAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Remediations.AsNoTracking().Where(r => r.Id == id).Select(r => r.Diff).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Remediation", id);
    }

    public async Task<IReadOnlyList<ValidationRunDto>> ValidationAsync(Guid remediationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.Remediations.AnyAsync(r => r.Id == remediationId, ct))
        {
            throw new NotFoundException("Remediation", remediationId);
        }

        var rows = await db.ValidationRuns.AsNoTracking().Where(v => v.RemediationId == remediationId).OrderBy(v => v.ExecutedAt).ToListAsync(ct);
        return rows.Select(v => new ValidationRunDto(v.Id, v.RemediationId, v.Outcome, v.Passed, v.Failed, JsonText.Parse(v.Report), v.Logs, v.DurationMs, v.ExecutedAt)).ToList();
    }

    /// <summary>FR-23 incident report as markdown: summary, timeline, root cause, evidence, fix, durations.</summary>
    public async Task<string> ReportAsync(string idOrKey, CancellationToken ct)
    {
        var incident = await GetAsync(idOrKey, ct);
        var timeline = await TimelineAsync(incident.Id.ToString(), 0, ct);
        var findings = await FindingsAsync(incident.Id.ToString(), ct);
        var evidence = await EvidenceAsync(incident.Id.ToString(), ct);
        var remediations = await RemediationsAsync(incident.Id.ToString(), ct);
        var inv = CultureInfo.InvariantCulture;

        var md = new StringBuilder();
        md.AppendLine(inv, $"# {incident.Key}: {incident.Title}");
        md.AppendLine();
        md.AppendLine(inv, $"- Service: {incident.ServiceName}");
        md.AppendLine(inv, $"- Severity: {incident.Severity}");
        md.AppendLine(inv, $"- State: {incident.State}");
        md.AppendLine(inv, $"- Started: {incident.StartedAt:u}");
        if (incident.ResolvedAt is { } resolved)
        {
            md.AppendLine(inv, $"- Resolved: {resolved:u} (time to resolve {(resolved - incident.StartedAt).TotalMinutes:F1} min)");
        }

        md.AppendLine();
        md.AppendLine("## Root cause");
        md.AppendLine();
        var root = findings.FirstOrDefault(f => f.Kind == FindingKind.RootCause) ?? findings.FirstOrDefault();
        md.AppendLine(root is null ? "Not determined yet." : $"{root.Description} (confidence {root.Confidence:0.00})");
        foreach (var location in findings.Where(f => f.Kind == FindingKind.CodeLocation))
        {
            md.AppendLine(inv, $"- Code location: {location.Description}");
        }

        md.AppendLine();
        md.AppendLine(inv, $"## Evidence ({evidence.Count})");
        md.AppendLine();
        foreach (var e in evidence)
        {
            md.AppendLine(inv, $"- {e.ObservedAt:HH:mm:ss} {e.Type} from {e.Source} (`{e.ToolCallId}`)");
        }

        md.AppendLine();
        md.AppendLine("## Fix");
        md.AppendLine();
        if (remediations.Count == 0)
        {
            md.AppendLine("No remediation proposed.");
        }

        foreach (var r in remediations)
        {
            md.AppendLine(inv, $"- Attempt {r.Attempt}: {r.Kind}, {r.Status}, {r.FilesChanged.Count} file(s), {r.LinesChanged} line(s). {r.Explanation}");
        }

        md.AppendLine();
        md.AppendLine("## Timeline");
        md.AppendLine();
        md.AppendLine("| # | Time | Event |");
        md.AppendLine("| --- | --- | --- |");
        foreach (var e in timeline)
        {
            md.AppendLine(inv, $"| {e.Sequence} | {e.OccurredAt:HH:mm:ss} | {e.Type} |");
        }

        return md.ToString();
    }

    internal static async Task<Guid> ResolveAsync(SentinelDbContext db, string idOrKey, CancellationToken ct)
    {
        if (Guid.TryParse(idOrKey, out var id))
        {
            return await db.Incidents.AnyAsync(i => i.Id == id, ct) ? id : throw new NotFoundException("Incident", idOrKey);
        }

        var key = idOrKey.ToUpperInvariant();
        var found = await db.Incidents.Where(i => i.Key == key).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(ct);
        return found ?? throw new NotFoundException("Incident", idOrKey);
    }

    private static RemediationDto ToDto(Domain.Entities.Remediation r, RollbackDto? rollback)
    {
        var (files, lines) = DiffStats(r.Diff);
        return new(r.Id, r.IncidentId, r.Kind, r.BranchName, r.Explanation, r.Risks, r.Attempt, r.Status, files, lines, r.CreatedAt,
            rollback is null ? null : new(rollback.Environment, rollback.TargetVersion, rollback.TargetImageTag, rollback.Status));
    }

    /// <summary>Files from "+++ b/..." headers; changed lines are +/- lines that are not headers.</summary>
    internal static (IReadOnlyList<string> Files, int Lines) DiffStats(string diff)
    {
        var files = new List<string>();
        var lines = 0;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var path = line[4..].Trim();
                if (path != "/dev/null")
                {
                    files.Add(path.StartsWith("b/", StringComparison.Ordinal) ? path[2..] : path);
                }
            }
            else if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                continue;
            }
            else if (line.StartsWith('+') || line.StartsWith('-'))
            {
                lines++;
            }
        }

        return (files.Distinct().ToList(), lines);
    }
}
