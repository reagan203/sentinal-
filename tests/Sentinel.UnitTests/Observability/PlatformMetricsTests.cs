using System.Diagnostics.Metrics;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.UnitTests.Observability;

/// <summary>PL-02: the Sentinel.Platform meter only ever uses bounded label keys and values (deep-end T10).</summary>
[Trait("Category", "Unit")]
public sealed class PlatformMetricsTests
{
    [Fact]
    [Trait("Id", "PL-02")]
    public void EveryInstrument_RecordsOnlyDeclaredLabelKeys_NoIdValues()
    {
        var seen = new List<(string Instrument, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == PlatformMetrics.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((i, _, tags, _) => { lock (seen) { seen.Add((i.Name, tags.ToArray())); } });
        listener.SetMeasurementEventCallback<double>((i, _, tags, _) => { lock (seen) { seen.Add((i.Name, tags.ToArray())); } });
        listener.Start();

        var id = Guid.NewGuid().ToString();
        PlatformMetrics.JobCompleted("incident.run", TimeSpan.FromSeconds(2));
        PlatformMetrics.JobCompleted(id, TimeSpan.FromSeconds(1));
        PlatformMetrics.WebhookDelivery("accepted");
        PlatformMetrics.SandboxRun("Passed");
        PlatformMetrics.GateVerdict("Passed");
        PlatformMetrics.EventPublished("IncidentCreated");
        PlatformMetrics.EventPublished("INC-1042 created");
        PlatformMetrics.SetJobsQueued(3);
        PlatformMetrics.SetIncidentsOpen(1);
        listener.RecordObservableInstruments();

        var mine = seen.Where(s => s.Instrument.StartsWith("sentinel.", StringComparison.Ordinal)).ToList();
        mine.Select(s => s.Instrument).Distinct().Order().ShouldBe(
        [
            "sentinel.events.published", "sentinel.gate.verdicts", "sentinel.incidents.open", "sentinel.job.duration",
            "sentinel.jobs.queued", "sentinel.sandbox.runs", "sentinel.webhook.deliveries",
        ]);
        foreach (var (instrument, tags) in mine)
        {
            tags.Length.ShouldBeLessThanOrEqualTo(1, instrument);
            tags.ShouldAllBe(t => PlatformMetrics.LabelKeys.Contains(t.Key));
            tags.ShouldAllBe(t => t.Value is string && ((string)t.Value!).Length <= 40);
        }

        mine.SelectMany(s => s.Tags).Select(t => (string)t.Value!).ShouldNotContain(id);
        mine.SelectMany(s => s.Tags).Select(t => (string)t.Value!).ShouldNotContain("INC-1042 created");
    }

    [Theory]
    [Trait("Id", "PL-02")]
    [InlineData("incident.run", "incident.run")]
    [InlineData("IncidentCreated", "IncidentCreated")]
    [InlineData("dev.sleep", "dev.sleep")]
    [InlineData("3f2b8c1e-0000-4000-8000-000000000000", "other")]
    [InlineData("INC-1042", "other")]
    [InlineData("", "other")]
    [InlineData("a-very-long-kind-name-that-goes-past-forty-chars", "other")]
    public void Bound_Value_FoldsAnythingUnexpectedIntoOther(string value, string expected) =>
        PlatformMetrics.Bound(value).ShouldBe(expected);
}
