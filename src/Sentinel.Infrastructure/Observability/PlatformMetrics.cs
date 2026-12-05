using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Sentinel.Infrastructure.Observability;

/// <summary>
/// The "Sentinel.Platform" meter (PL-02 slice D). Bounded labels only (deep-end T10): job kind, webhook result,
/// sandbox outcome, gate verdict and event type are all small fixed sets; never ids. Gauges read in-memory values set
/// by the worker's PlatformGaugeRefresher, never the database inside an observable callback (deep-end T11).
/// Through the Collector's Prometheus exporter the names become sentinel_jobs_queued, sentinel_job_duration_seconds,
/// sentinel_webhook_deliveries_total, sentinel_sandbox_runs_total, sentinel_gate_verdicts_total,
/// sentinel_events_published_total and sentinel_incidents_open.
/// </summary>
public static class PlatformMetrics
{
    public const string MeterName = "Sentinel.Platform";

    /// <summary>Every label key this meter ever uses (checked by a unit test).</summary>
    public static readonly IReadOnlySet<string> LabelKeys = new HashSet<string>(StringComparer.Ordinal) { "kind", "result", "outcome", "type" };

    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<double> JobDuration;
    private static readonly Counter<long> WebhookDeliveries;
    private static readonly Counter<long> SandboxRuns;
    private static readonly Counter<long> GateVerdicts;
    private static readonly Counter<long> EventsPublished;
    private static long _jobsQueued;
    private static long _incidentsOpen;

#pragma warning disable CA1810 // explicit static constructor keeps the instrument set in one readable block
    static PlatformMetrics()
#pragma warning restore CA1810
    {
        Meter.CreateObservableGauge("sentinel.jobs.queued", () => Interlocked.Read(ref _jobsQueued), "{job}", "Jobs waiting to run (Queued, NotBefore reached).");
        Meter.CreateObservableGauge("sentinel.incidents.open", () => Interlocked.Read(ref _incidentsOpen), "{incident}", "Incidents not Resolved or Closed.");
        JobDuration = Meter.CreateHistogram<double>("sentinel.job.duration", "s", "Job handler duration.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 180, 600] });
        WebhookDeliveries = Meter.CreateCounter<long>("sentinel.webhook.deliveries", "{delivery}", "GitHub webhook deliveries by result.");
        SandboxRuns = Meter.CreateCounter<long>("sentinel.sandbox.runs", "{run}", "Sandbox runs by outcome.");
        GateVerdicts = Meter.CreateCounter<long>("sentinel.gate.verdicts", "{verdict}", "Deployment gate verdicts stored, by result.");
        EventsPublished = Meter.CreateCounter<long>("sentinel.events.published", "{event}", "Incident events published, by type.");
    }

    public static void SetJobsQueued(long value) => Interlocked.Exchange(ref _jobsQueued, value);

    public static void SetIncidentsOpen(long value) => Interlocked.Exchange(ref _incidentsOpen, value);

    public static void JobCompleted(string kind, TimeSpan duration) => JobDuration.Record(duration.TotalSeconds, new TagList { { "kind", Bound(kind) } });

    /// <summary>result: accepted | duplicate | bad_signature.</summary>
    public static void WebhookDelivery(string result) => WebhookDeliveries.Add(1, new TagList { { "result", result } });

    /// <summary>outcome: the ValidationOutcome name (Passed, Failed, Inconclusive).</summary>
    public static void SandboxRun(string outcome) => SandboxRuns.Add(1, new TagList { { "outcome", outcome } });

    /// <summary>result: the VerificationResultKind name.</summary>
    public static void GateVerdict(string result) => GateVerdicts.Add(1, new TagList { { "result", result } });

    /// <summary>type: the IncidentEventTypes name (a fixed set from events.schema.json).</summary>
    public static void EventPublished(string type) => EventsPublished.Add(1, new TagList { { "type", Bound(type) } });

    /// <summary>
    /// Kinds and types are code constants (letters, dots, underscores, dashes; never digits). Anything else, such as
    /// an id that slipped in, or anything long, is folded into "other" so the label set stays bounded.
    /// </summary>
    public static string Bound(string value) => value.Length is > 0 and <= 40 && value.All(c => char.IsAsciiLetter(c) || c is '.' or '_' or '-') ? value : "other";
}
