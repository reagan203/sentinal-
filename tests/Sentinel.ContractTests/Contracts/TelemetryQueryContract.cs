using Sentinel.Contracts;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-01..CT-03. Subclasses provide an ITelemetryQuery seeded with the INC-1042 telemetry fixture.</summary>
[Trait("Category", "Contract")]
public abstract class TelemetryQueryContract
{
    protected const string Service = "payments-api";

    protected abstract Task<ITelemetryQuery> CreateSutAsync();

    /// <summary>The time range the seeded fixture covers (the fake uses fixed fixture times; real seeding may shift them).</summary>
    protected abstract (DateTimeOffset From, DateTimeOffset To) FixtureWindow { get; }

    [Fact]
    [Trait("Id", "CT-01")]
    public async Task GetMetricSeries_Window_PointsAscendingAndInsideWindow()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;
        var mid = from + (to - from) / 2;

        var points = await sut.GetMetricSeriesAsync(Service, MetricNames.PoolUsagePct, from.AddMinutes(5), mid, CancellationToken.None);

        points.ShouldNotBeEmpty();
        points.ShouldAllBe(p => p.Timestamp >= from.AddMinutes(5) && p.Timestamp <= mid);
        points.Select(p => p.Timestamp).ShouldBeInOrder(SortDirection.Ascending);
        points.ShouldAllBe(p => !double.IsNaN(p.Value) && !double.IsInfinity(p.Value));
    }

    [Fact]
    [Trait("Id", "CT-01")]
    public async Task GetMetricSeries_UnknownMetric_ThrowsArgumentException()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;
        await Should.ThrowAsync<ArgumentException>(() => sut.GetMetricSeriesAsync(Service, "no_such_metric", from, to, CancellationToken.None));
    }

    [Fact]
    [Trait("Id", "CT-02")]
    public async Task SearchLogs_TextAndWindow_ReturnsMatchingAscending()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;

        var logs = await sut.SearchLogsAsync(Service, "CONNECTION POOL HAS BEEN EXHAUSTED", from, to, 50, CancellationToken.None);

        logs.Count.ShouldBe(50);
        logs.ShouldAllBe(l => l.Body.Contains("connection pool has been exhausted", StringComparison.OrdinalIgnoreCase));
        logs.ShouldAllBe(l => l.Timestamp >= from && l.Timestamp <= to);
        logs.Select(l => l.Timestamp).ShouldBeInOrder(SortDirection.Ascending);
    }

    [Fact]
    [Trait("Id", "CT-02")]
    public async Task SearchLogs_LimitAbove200_CappedAt200()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;

        var logs = await sut.SearchLogsAsync(Service, null, from, to, 1000, CancellationToken.None);

        logs.Count.ShouldBe(200);
    }

    [Fact]
    [Trait("Id", "CT-02")]
    public async Task SearchLogs_WindowWithoutLogs_ReturnsEmpty()
    {
        var sut = await CreateSutAsync();
        var (from, _) = FixtureWindow;

        var logs = await sut.SearchLogsAsync(Service, null, from.AddDays(-2), from.AddDays(-1), 10, CancellationToken.None);

        logs.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "CT-03")]
    public async Task AllQueries_UnknownService_ReturnEmptyNeverThrow()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;

        (await sut.GetMetricSeriesAsync("no-such-service", MetricNames.ErrorRate, from, to, CancellationToken.None)).ShouldBeEmpty();
        (await sut.SearchLogsAsync("no-such-service", "x", from, to, 10, CancellationToken.None)).ShouldBeEmpty();
        (await sut.GetSlowTracesAsync("no-such-service", from, to, 10, CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "CT-03")]
    public async Task GetSlowTraces_Window_SlowestFirstWithSlowestSpan()
    {
        var sut = await CreateSutAsync();
        var (from, to) = FixtureWindow;

        var traces = await sut.GetSlowTracesAsync(Service, from, to, 5, CancellationToken.None);

        traces.Count.ShouldBe(5);
        traces.Select(t => t.DurationMs).ShouldBeInOrder(SortDirection.Descending);
        traces[0].SlowestSpanName.ShouldBe("db.connect");
    }
}
