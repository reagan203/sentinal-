using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>
/// PL-02 slice C [EXT]: five past incidents (INC-1037..INC-1041) for Dev 3's History screen, each with evidence,
/// findings, a remediation, agent runs and a full timeline, so the report endpoint has something to render. Resolved
/// over the last three weeks. Seeded only when Sentinel:Seed:History is true (Development, Demo and Fixture
/// appsettings), idempotent by key, and restored by the demo reset (which truncates incidents, then re-seeds).
/// With them in place, the live demo incident gets the next key: INC-1042, the fixture's number.
/// Ids are deterministic so the History screen and reports are stable across resets.
/// </summary>
public static class HistorySeed
{
    public const string ConfigKey = "Sentinel:Seed:History";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Past(
        int Number, int DaysAgo, int Minutes, Severity Severity, string Title, string Rule, double Triggering,
        string RootCause, string? CodeLocation, RemediationKind Fix, string Explanation, string Diff, bool ValidationRetry, bool Closed,
        (EvidenceType Type, string Source, string Summary)[] Evidence);

    private static readonly Past[] Incidents =
    [
        new(1037, 21, 38, Severity.High, "payments-api p95 latency 3.4 s", "LatencyP95 > 2000 ms for 2 windows", 3412,
            "N+1 query in GetPaymentHistoryAsync: one SELECT per line item after the v1.3.0 history endpoint change",
            "demo/PaymentsApi/src/Services/PaymentHistory.cs: GetPaymentHistoryAsync (lines 22-41)",
            RemediationKind.CodePatch, "Load line items with one JOIN instead of a query per item.",
            Diff("demo/PaymentsApi/src/Services/PaymentHistory.cs", "foreach (var item in items) await LoadAsync(item);", "await LoadAllAsync(items);"),
            false, true,
            [(EvidenceType.Metric, "prometheus", "p95 rose from 180 ms to 3.4 s at 09:12 on /payments/{id}/history"),
             (EvidenceType.Trace, "postgres:TelemetrySpans", "Slow traces carry 140+ child db spans each"),
             (EvidenceType.Deployment, "postgres:Deployments", "v1.3.0 reached production 6 minutes before the rise"),
             (EvidenceType.CodeRef, "github", "GetPaymentHistoryAsync awaits a query inside a loop")]),
        new(1038, 15, 22, Severity.Critical, "payments-api error rate 31%", "ErrorRate > 10% for 2 windows", 0.31,
            "A null CurrencyCode from the legacy checkout reached FeeCalculator.Calculate and threw on every EUR payment",
            "demo/PaymentsApi/src/Services/FeeCalculator.cs: Calculate (lines 14-19)",
            RemediationKind.CodePatch, "Treat a missing currency as the account default instead of dereferencing it.",
            Diff("demo/PaymentsApi/src/Services/FeeCalculator.cs", "var rate = Rates[request.CurrencyCode.ToUpperInvariant()];", "var rate = Rates[(request.CurrencyCode ?? account.Currency).ToUpperInvariant()];"),
            true, true,
            [(EvidenceType.Metric, "prometheus", "5xx ratio 31% on POST /payments, other routes flat"),
             (EvidenceType.Log, "postgres:TelemetryLogs", "1,912 NullReferenceException logs from FeeCalculator.Calculate"),
             (EvidenceType.Trace, "postgres:TelemetrySpans", "Failing spans all have currency=null and client=legacy-checkout"),
             (EvidenceType.CodeRef, "github", "Calculate dereferences CurrencyCode without a null check")]),
        new(1039, 11, 17, Severity.Medium, "payments-api pool usage 96%", "PoolUsage > 90% for 2 windows", 0.96,
            "Refund job held a connection across an HTTP call to the bank stub, starving the request pool",
            "demo/PaymentsApi/src/Services/RefundService.cs: ProcessRefundAsync (lines 30-52)",
            RemediationKind.CodePatch, "Call the bank before opening the connection, then write in one short transaction.",
            Diff("demo/PaymentsApi/src/Services/RefundService.cs", "await using var conn = await _dataSource.OpenConnectionAsync(ct);", "var receipt = await _bank.RefundAsync(refund, ct);"),
            false, false,
            [(EvidenceType.Metric, "prometheus", "db_pool_connections_in_use at 48 of 50 for 9 minutes"),
             (EvidenceType.Trace, "postgres:TelemetrySpans", "refund spans hold a db connection for 4-6 s around bank.refund"),
             (EvidenceType.Commit, "github", "Refund batching shipped in v1.3.4 the day before")]),
        new(1040, 7, 12, Severity.High, "payments-api error rate 18% after v1.4.0", "ErrorRate > 10% for 2 windows", 0.18,
            "v1.4.0 renamed the PaymentStatus enum value Settled to Completed; rows written by v1.3.x failed to parse",
            null,
            RemediationKind.Rollback, "Roll production back to v1.3.6, the last verified version; a forward fix follows in a PR.",
            string.Empty,
            false, true,
            [(EvidenceType.Metric, "prometheus", "5xx ratio jumped from 0.2% to 18% within one window of the v1.4.0 deploy"),
             (EvidenceType.Deployment, "postgres:Deployments", "v1.4.0 deployed to production at 14:02; v1.3.6 verified Passed"),
             (EvidenceType.Log, "postgres:TelemetryLogs", "ArgumentException: Requested value 'Settled' was not found")]),
        new(1041, 3, 9, Severity.Low, "payments-api p95 latency 2.3 s on /health/ready", "LatencyP95 > 2000 ms for 2 windows", 2310,
            "The readiness probe ran a full COUNT(*) on Payments; the table had grown past 2 million rows",
            "demo/PaymentsApi/src/Health/DatabaseHealthCheck.cs: CheckHealthAsync (lines 11-18)",
            RemediationKind.CodePatch, "Probe with SELECT 1 instead of counting rows.",
            Diff("demo/PaymentsApi/src/Health/DatabaseHealthCheck.cs", "SELECT COUNT(*) FROM \"Payments\"", "SELECT 1"),
            false, true,
            [(EvidenceType.Metric, "prometheus", "Only /health/ready is slow; business routes are under 200 ms"),
             (EvidenceType.Trace, "postgres:TelemetrySpans", "Each probe runs a 2.2 s sequential scan"),
             (EvidenceType.CodeRef, "github", "CheckHealthAsync counts every row in Payments")]),
    ];

    /// <summary>The happy path from Detected to Resolved (with a validation retry when asked).</summary>
    private static IEnumerable<IncidentState> Path(Past p)
    {
        yield return IncidentState.Investigating;
        yield return IncidentState.Diagnosing;
        yield return IncidentState.AnalyzingCode;
        yield return IncidentState.Remediating;
        yield return IncidentState.Validating;
        if (p.ValidationRetry)
        {
            yield return IncidentState.ValidationFailed;
            yield return IncidentState.Remediating;
            yield return IncidentState.Validating;
        }

        foreach (var s in new[]
                 {
                     IncidentState.AwaitingApproval, IncidentState.Approved, IncidentState.PullRequestOpened, IncidentState.CIRunning,
                     IncidentState.DeployingStaging, IncidentState.VerifyingStaging, IncidentState.AwaitingProductionApproval,
                     IncidentState.DeployingProduction, IncidentState.VerifyingRecovery, IncidentState.Resolved,
                 })
        {
            yield return s;
        }

        if (p.Closed)
        {
            yield return IncidentState.Closed;
        }
    }

    /// <summary>Adds the incidents that are missing; returns the number of incidents created.</summary>
    public static async Task<int> SeedAsync(SentinelDbContext db, Guid serviceId, IClock clock, CancellationToken ct)
    {
        var keys = Incidents.Select(p => $"INC-{p.Number}").ToArray();
        var existing = await db.Incidents.Where(i => keys.Contains(i.Key)).Select(i => i.Key).ToListAsync(ct);
        var created = 0;
        foreach (var p in Incidents.Where(p => !existing.Contains($"INC-{p.Number}")))
        {
            Add(db, p, serviceId, clock.UtcNow);
            created++;
        }

        await db.SaveChangesAsync(ct);
        return created;
    }

    private static void Add(SentinelDbContext db, Past p, Guid serviceId, DateTimeOffset now)
    {
        var id = Id(p.Number, 0);
        var started = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-p.DaysAgo).AddHours(9 + (p.Number % 6)).AddMinutes(p.Number % 50);
        var resolved = started.AddMinutes(p.Minutes);
        var incident = new Incident
        {
            Id = id, Key = $"INC-{p.Number}", ServiceId = serviceId, Title = p.Title, Severity = p.Severity,
            State = p.Closed ? IncidentState.Closed : IncidentState.Resolved, Fingerprint = $"payments-api:history:{p.Number}",
            StartedAt = started, ResolvedAt = resolved,
        };

        var investigation = new Investigation
        {
            Id = Id(p.Number, 1), IncidentId = id, Status = InvestigationStatus.Completed, StartedAt = started.AddSeconds(5), CompletedAt = started.AddMinutes(4),
        };
        var agents = new[] { ("investigation", 41_000L, 9_800, 1_400), ("diagnosis", 23_000L, 6_200, 900), ("remediation", 30_000L, 7_400, 1_700) }
            .Select((a, i) => new AgentRun
            {
                Id = Id(p.Number, 10 + i), InvestigationId = investigation.Id, Agent = a.Item1, Status = AgentRunStatus.Succeeded, Model = "seeded-history",
                Input = "{}", Output = "{}", InputTokens = a.Item3, OutputTokens = a.Item4, DurationMs = a.Item2, StartedAt = started.AddSeconds(5 + (i * 60)),
            }).ToList();
        investigation.AgentRuns.AddRange(agents);

        var evidence = p.Evidence.Select((e, i) => new EvidenceItem(Id(p.Number, 20 + i), id, e.Type, e.Source, $"toolu_hist{p.Number}_{i:00}",
            JsonSerializer.Serialize(new { summary = e.Summary }, Json), started.AddSeconds(20 + (i * 25)))).ToList();
        var evidenceIds = evidence.Select(e => e.Id).ToList();

        var findings = new List<Finding>
        {
            new() { Id = Id(p.Number, 30), IncidentId = id, AgentRunId = agents[1].Id, Kind = FindingKind.Hypothesis, Description = "Load or a downstream dependency changed", Confidence = 0.30m, Disproof = "Traffic and dependency latency were flat during the incident", EvidenceIds = [evidenceIds[0]] },
            new() { Id = Id(p.Number, 31), IncidentId = id, AgentRunId = agents[1].Id, Kind = FindingKind.RootCause, Description = p.RootCause, Confidence = 0.91m, EvidenceIds = evidenceIds },
        };
        if (p.CodeLocation is { } location)
        {
            findings.Add(new() { Id = Id(p.Number, 32), IncidentId = id, AgentRunId = agents[2].Id, Kind = FindingKind.CodeLocation, Description = location, Confidence = 0.88m, EvidenceIds = [evidenceIds[^1]] });
        }

        var remediation = new Remediation
        {
            Id = Id(p.Number, 40), IncidentId = id, Kind = p.Fix, BranchName = p.Fix == RemediationKind.CodePatch ? FixBranches.For($"INC-{p.Number}") : null,
            Diff = p.Diff, Explanation = p.Explanation, Risks = "Low: one method, covered by the existing tests.", Attempt = p.ValidationRetry ? 2 : 1,
            Status = p.Fix == RemediationKind.CodePatch ? RemediationStatus.PullRequestOpened : RemediationStatus.Approved, CreatedAt = started.AddMinutes(5),
        };

        // Timeline: detection, investigation, evidence, findings, every state change, resolution. Payloads follow
        // contracts/events.schema.json (ids and short summaries only).
        var events = new List<(string Type, object Payload)>
        {
            (IncidentEventTypes.IncidentDetected, new { incidentId = id, serviceId, severity = p.Severity.ToString(), rule = p.Rule, triggeringValue = p.Triggering }),
            (IncidentEventTypes.InvestigationStarted, new { investigationId = investigation.Id }),
        };
        var states = Path(p).ToList();
        var from = IncidentState.Detected;
        foreach (var to in states)
        {
            events.Add((IncidentEventTypes.IncidentStateChanged, new { from = from.ToString(), to = to.ToString(), reason = (string?)null }));
            if (to == IncidentState.Investigating)
            {
                events.AddRange(evidence.Zip(p.Evidence).Select(x => (IncidentEventTypes.EvidenceCollected,
                    (object)new { evidenceId = x.First.Id, type = x.Second.Type.ToString(), source = x.Second.Source, summary = x.Second.Summary })));
                events.Add((IncidentEventTypes.AgentCompleted, new { agentRunId = agents[0].Id, agent = agents[0].Agent, succeeded = true, summary = $"{evidence.Count} evidence items collected", durationMs = agents[0].DurationMs, tokens = agents[0].InputTokens + agents[0].OutputTokens }));
            }
            else if (to == IncidentState.Diagnosing)
            {
                events.AddRange(findings.Select(f => (IncidentEventTypes.FindingCreated,
                    (object)new { findingId = f.Id, kind = f.Kind.ToString(), confidence = f.Confidence, evidenceIds = f.EvidenceIds, summary = Short(f.Description) })));
            }

            from = to;
        }

        events.Add((IncidentEventTypes.IncidentResolved, new { resolvedAt = resolved, durationSeconds = (long)(resolved - started).TotalSeconds }));

        var span = resolved - started;
        for (var i = 0; i < events.Count; i++)
        {
            db.IncidentEvents.Add(new IncidentEvent
            {
                IncidentId = id, Sequence = i + 1, Type = events[i].Type, Payload = JsonSerializer.Serialize(events[i].Payload, Json),
                CreatedAt = started + (span * ((double)i / Math.Max(1, events.Count - 1))),
            });
        }

        incident.LastSequence = events.Count;
        incident.Investigations.Add(investigation);
        incident.Evidence.AddRange(evidence);
        incident.Findings.AddRange(findings);
        incident.Remediations.Add(remediation);
        db.Incidents.Add(incident);
    }

    private static string Short(string text) => text.Length <= 280 ? text : text[..277] + "...";

    private static string Diff(string path, string removed, string added) => $"""
        diff --git a/{path} b/{path}
        --- a/{path}
        +++ b/{path}
        @@ -1,1 +1,1 @@
        -        {removed}
        +        {added}

        """;

    /// <summary>Stable ids: 0e1b7000-0000-4000-8000-00000NNNNPP (incident number, part).</summary>
    private static Guid Id(int number, int part) => Guid.Parse($"0e1b7000-0000-4000-8000-{number:0000000}{part:00000}");
}
