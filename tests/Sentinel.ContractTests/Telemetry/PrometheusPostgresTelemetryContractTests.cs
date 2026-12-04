using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.ContractTests.Contracts;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Telemetry;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Telemetry;

/// <summary>
/// A prom/prometheus container whose TSDB is backfilled with promtool from the INC-1042 metrics before Prometheus
/// starts (PL-08). The fixture series is shifted to end one minute ago.
/// </summary>
public sealed class BackfilledPrometheusFixture : IAsyncLifetime
{
    public const string Image = "prom/prometheus:v3.16.0";

    private IContainer? _container;
    private readonly SemaphoreSlim _seedLock = new(1, 1);
    private string? _connectionString;

    public PrometheusSeed.Fixture Metrics { get; } = PrometheusSeed.LoadMetrics(TestFixtures.IncidentDir);

    /// <summary>Applied to every fixture timestamp (whole seconds).</summary>
    public TimeSpan Shift { get; private set; }

    public Uri BaseUrl { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var end = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds());
        Shift = end - Metrics.To;
        var openMetrics = PrometheusSeed.ToOpenMetrics(Metrics, Shift);

        _container = new ContainerBuilder(Image)
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(openMetrics), FilePath.Of("/seed/metrics.om"))
            .WithEntrypoint("/bin/sh", "-c")
            .WithCommand(
                "promtool tsdb create-blocks-from openmetrics /seed/metrics.om /prometheus && " +
                "exec /bin/prometheus --config.file=/etc/prometheus/prometheus.yml --storage.tsdb.path=/prometheus")
            .WithPortBinding(9090, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9090).ForPath("/-/ready")))
            .Build();
        await _container.StartAsync();
        BaseUrl = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(9090)}/");
    }

    /// <summary>One migrated database per test class, seeded once with the shifted logs and spans.</summary>
    public async Task<string> SeededDatabaseAsync(PostgresFixture postgres)
    {
        await _seedLock.WaitAsync();
        try
        {
            if (_connectionString is null)
            {
                var cs = await postgres.CreateMigratedDatabaseAsync();
                var writer = new TelemetryWriter(PostgresFixture.CreateFactory(cs));
                await writer.WriteAsync(
                    PrometheusSeed.Logs(TestFixtures.IncidentDir, Shift),
                    PrometheusSeed.Spans(TestFixtures.IncidentDir, Shift),
                    CancellationToken.None);
                _connectionString = cs;
            }

            return _connectionString;
        }
        finally
        {
            _seedLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        _seedLock.Dispose();
    }
}

/// <summary>PL-T18: CT-01..CT-03 against PrometheusPostgresTelemetryQuery on real Prometheus and Postgres.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Id", "PL-T18")]
[Trait("Category", "Integration")]
public sealed class PrometheusPostgresTelemetryContractTests(PostgresFixture postgres, BackfilledPrometheusFixture prometheus)
    : TelemetryQueryContract, IClassFixture<BackfilledPrometheusFixture>
{
    protected override (DateTimeOffset From, DateTimeOffset To) FixtureWindow =>
        (prometheus.Metrics.From + prometheus.Shift, prometheus.Metrics.To + prometheus.Shift);

    protected override async Task<ITelemetryQuery> CreateSutAsync() => await CreateRealAsync();

    [Fact]
    public async Task GetMetricSeries_PoolUsageAtPeak_MatchesFixture()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        var points = await sut.GetMetricSeriesAsync(Service, MetricNames.PoolUsagePct, from, to, CancellationToken.None);

        points.ShouldNotBeEmpty();
        points.Max(p => p.Value).ShouldBe(100, 0.001);
        points.Min(p => p.Value).ShouldBeLessThan(10);
    }

    [Fact]
    public async Task GetMetricSeries_ErrorRateDuringIncident_RisesAboveTenPercent()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        var points = await sut.GetMetricSeriesAsync(Service, MetricNames.ErrorRate, from, to, CancellationToken.None);

        points.ShouldNotBeEmpty();
        points.Min(p => p.Value).ShouldBeLessThan(0.01);
        points.Max(p => p.Value).ShouldBeGreaterThan(0.10);
        points.ShouldAllBe(p => p.Value >= 0 && p.Value <= 1);
    }

    [Fact]
    public async Task GetMetricSeries_P95AboveTopBucket_LabelledSaturated()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        var points = await sut.GetMetricSeriesAsync(Service, MetricNames.P95LatencyMs, from, to, CancellationToken.None);

        var saturated = points.Where(p => p.Labels.GetValueOrDefault(MetricNames.Labels.Saturated) == "true").ToList();
        saturated.ShouldNotBeEmpty();
        var topMs = PrometheusSeed.Buckets[^1] * 1000;
        saturated.ShouldAllBe(p => Math.Abs(p.Value - topMs) < 0.01);
        points.Where(p => p.Value < 1000).ShouldAllBe(p => !p.Labels.ContainsKey(MetricNames.Labels.Saturated));
    }

    [Fact]
    public async Task GetMetricSeries_TrafficAbsent_ZeroWhileTrafficFlows()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        var points = await sut.GetMetricSeriesAsync(Service, MetricNames.TrafficAbsent, from.AddMinutes(2), to, CancellationToken.None);

        points.ShouldNotBeEmpty();
        points.ShouldAllBe(p => p.Value == 0);
    }

    [Fact]
    public async Task GetMetricSeries_EnvironmentFilter_OtherEnvironmentEmpty()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        (await sut.GetMetricSeriesAsync(Service, MetricNames.PoolInUse, from, to, "production", CancellationToken.None)).ShouldNotBeEmpty();
        (await sut.GetMetricSeriesAsync(Service, MetricNames.PoolInUse, from, to, "staging", CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetMetricSeriesByVersion_RequestRate_KeyedByServiceVersion()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        var byVersion = await sut.GetMetricSeriesByVersionAsync(Service, MetricNames.RequestRate, from, to, null, CancellationToken.None);

        byVersion.Keys.ShouldBe(["1.4.2"]);
        byVersion["1.4.2"].ShouldNotBeEmpty();
    }

    [Fact]
    public async Task SearchLogs_LikeWildcardsInText_MatchLiterally()
    {
        var sut = await CreateRealAsync();
        var (from, to) = FixtureWindow;

        (await sut.SearchLogsAsync(Service, "%", from, to, 10, CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetMetricSeries_PrometheusDown_ThrowsTelemetryUnavailable()
    {
        var cs = await prometheus.SeededDatabaseAsync(postgres);
        var sut = Create(cs, new Uri("http://127.0.0.1:1/"));
        var (from, to) = FixtureWindow;

        await Should.ThrowAsync<TelemetryUnavailableException>(() =>
            sut.GetMetricSeriesAsync(Service, MetricNames.ErrorRate, from, to, CancellationToken.None));
    }

    private async Task<PrometheusPostgresTelemetryQuery> CreateRealAsync() =>
        Create(await prometheus.SeededDatabaseAsync(postgres), prometheus.BaseUrl);

    private static PrometheusPostgresTelemetryQuery Create(string connectionString, Uri prometheusUrl)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Sentinel"] = connectionString,
                ["Sentinel:Prometheus:BaseUrl"] = prometheusUrl.ToString(),
            })
            .Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration)
            .AddSentinelTelemetryQuery(configuration).BuildServiceProvider();
        return services.GetRequiredService<PrometheusPostgresTelemetryQuery>();
    }
}
