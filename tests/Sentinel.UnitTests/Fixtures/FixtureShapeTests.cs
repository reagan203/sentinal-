using System.Text.Json;
using Sentinel.Contracts;

namespace Sentinel.UnitTests.Fixtures;

[Trait("Category", "Unit")]
public sealed class FixtureShapeTests
{
    private static string Fixture(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sentinel.sln")))
        {
            dir = dir.Parent;
        }

        dir.ShouldNotBeNull("repository root not found");
        return Path.Combine([dir.FullName, "fixtures", .. parts]);
    }

    [Fact]
    [Trait("Id", "J-04-T1")]
    public void MetricsFixture_SeriesNames_EqualMetricNames()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Fixture("inc-1042", "telemetry", "metrics.json")));
        var names = doc.RootElement.GetProperty("series").EnumerateObject().Select(p => p.Name).Order().ToList();
        names.ShouldBe(MetricNames.All.Order().ToList());
    }

    [Fact]
    [Trait("Id", "J-04-T2")]
    public void LogsFixture_PoolTimeouts_UseRealNpgsqlMessage()
    {
        var text = File.ReadAllText(Fixture("inc-1042", "telemetry", "logs.json"));
        text.ShouldContain("The connection pool has been exhausted");
        text.ShouldNotContain("Timeout acquiring database connection");
    }

    [Fact]
    [Trait("Id", "J-04-T3")]
    public void EventsFixture_Has64EventsOfKnownTypes()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Fixture("inc-1042", "events.json")));
        var events = doc.RootElement.GetProperty("events").EnumerateArray().ToList();
        events.Count.ShouldBe(64);
        events.ShouldAllBe(e => IncidentEventTypes.All.Contains(e.GetProperty("type").GetString()!));
    }
}
