using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace PaymentsApi.Telemetry;

/// <summary>
/// PaymentsApi's own telemetry: the "PaymentsApi" ActivitySource (db.connect spans) and Meter.
/// Metric names follow docs/srs (telemetry guide 2.1 and 4.1); Prometheus sees them as
/// db_pool_connections_in_use, db_pool_connections_max and payments_processed_total.
/// Labels stay bounded: the only one is outcome (accepted | failed).
/// </summary>
public sealed class PaymentsTelemetry
{
    public const string SourceName = "PaymentsApi";

    public static readonly ActivitySource ActivitySource = new(SourceName);

    private readonly Counter<long> _processed;

    public PaymentsTelemetry(IMeterFactory meterFactory, PoolMonitor pool)
    {
        var meter = meterFactory.Create(SourceName);
        meter.CreateObservableGauge(
            "db.pool.connections_in_use",
            () => pool.Read().InUse,
            unit: "{connection}",
            description: "Connections borrowed from the payments pool and not yet returned.");
        meter.CreateObservableGauge(
            "db.pool.connections_max",
            () => pool.Read().Max,
            unit: "{connection}",
            description: "Maximum size of the payments pool.");
        _processed = meter.CreateCounter<long>(
            "payments.processed",
            unit: "{payment}",
            description: "Payments handled, by outcome.");
    }

    public void PaymentAccepted() => _processed.Add(1, new KeyValuePair<string, object?>("outcome", "accepted"));

    public void PaymentFailed() => _processed.Add(1, new KeyValuePair<string, object?>("outcome", "failed"));
}
