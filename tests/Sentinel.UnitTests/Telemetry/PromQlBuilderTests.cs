using Sentinel.Contracts;
using Sentinel.Infrastructure.Telemetry;

namespace Sentinel.UnitTests.Telemetry;

/// <summary>PL-T19: the exact PromQL Sentinel sends (PL-08). Unit tests; the SRS lists PL-T19 as Integration.</summary>
[Trait("Id", "PL-T19")]
[Trait("Category", "Unit")]
public sealed class PromQlBuilderTests
{
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    [Fact]
    public void Build_ErrorRateFiveMinutes_ExactPromQl()
    {
        PromQlBuilder.Build(MetricNames.ErrorRate, "payments-api", window: FiveMinutes).ShouldBe(
            "sum(rate(http_server_request_duration_seconds_count{service_name=\"payments-api\",http_response_status_code=~\"5..\"}[5m]))"
            + " / clamp_min(sum(rate(http_server_request_duration_seconds_count{service_name=\"payments-api\"}[5m])), 1e-9)");
    }

    [Fact]
    public void Build_P95FiveMinutes_ExactPromQl()
    {
        PromQlBuilder.Build(MetricNames.P95LatencyMs, "payments-api", window: FiveMinutes).ShouldBe(
            "1000 * histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket{service_name=\"payments-api\"}[5m])))");
    }

    [Fact]
    public void Build_EnvironmentGiven_AddsEnvironmentFilter()
    {
        PromQlBuilder.Build(MetricNames.PoolUsagePct, "payments-api", "production").ShouldBe(
            "100 * sum(db_pool_connections_in_use{service_name=\"payments-api\",deployment_environment=\"production\"})"
            + " / clamp_min(sum(db_pool_connections_max{service_name=\"payments-api\",deployment_environment=\"production\"}), 1)");
    }

    [Fact]
    public void Build_DefaultWindow_Is30Seconds()
    {
        PromQlBuilder.Build(MetricNames.RequestRate, "payments-api")
            .ShouldBe("sum(rate(http_server_request_duration_seconds_count{service_name=\"payments-api\"}[30s]))");
        PromQlBuilder.Build(MetricNames.RequestCount, "payments-api", window: PromQlBuilder.ChartWindow)
            .ShouldBe("sum(increase(http_server_request_duration_seconds_count{service_name=\"payments-api\"}[1m]))");
    }

    [Fact]
    public void Build_TrafficAbsent_UsesAbsentOverTimeOneMinute()
    {
        PromQlBuilder.Build(MetricNames.TrafficAbsent, "payments-api", "staging")
            .ShouldBe("absent_over_time(http_server_request_duration_seconds_count{service_name=\"payments-api\",deployment_environment=\"staging\"}[1m])");
    }

    [Fact]
    public void Build_ByVersion_GroupsByServiceVersion()
    {
        PromQlBuilder.Build(MetricNames.P95LatencyMs, "payments-api", byVersion: true).ShouldBe(
            "1000 * histogram_quantile(0.95, sum by (le, service_version) (rate(http_server_request_duration_seconds_bucket{service_name=\"payments-api\"}[30s])))");
        PromQlBuilder.Build(MetricNames.RequestRate, "payments-api", byVersion: true)
            .ShouldBe("sum by (service_version)(rate(http_server_request_duration_seconds_count{service_name=\"payments-api\"}[30s]))");
    }

    [Fact]
    public void Build_LabelValueWithQuotesAndBackslash_IsEscaped()
    {
        // Input: pay"ments\api<newline> and prod"}  Expected label values: pay\"ments\\api\n and prod\"}
        PromQlBuilder.Build(MetricNames.PoolInUse, "pay\"ments\\api\n", "prod\"}")
            .ShouldBe(@"sum(db_pool_connections_in_use{service_name=""pay\""ments\\api\n"",deployment_environment=""prod\""}""})");
    }

    [Fact]
    public void Build_UnknownMetric_ThrowsListingValidNames()
    {
        var ex = Should.Throw<ArgumentException>(() => PromQlBuilder.Build("cpu", "payments-api"));
        ex.Message.ShouldContain("error_rate");
        ex.Message.ShouldContain("traffic_absent");
    }

    [Fact]
    public void Build_EveryLogicalMetric_IsMapped()
    {
        foreach (var metric in MetricNames.All)
        {
            PromQlBuilder.Build(metric, "payments-api").ShouldContain("service_name=\"payments-api\"");
        }
    }

    [Theory]
    [InlineData(60, 5)]
    [InlineData(600, 5)]
    [InlineData(1800, 15)]
    [InlineData(3600, 30)]
    public void Step_Window_IsMaxOf5sAndWindowOver120(int windowSeconds, int expectedStepSeconds)
    {
        var to = DateTimeOffset.UnixEpoch.AddDays(1);
        PromQlBuilder.Step(to.AddSeconds(-windowSeconds), to).ShouldBe(TimeSpan.FromSeconds(expectedStepSeconds));
    }

    [Fact]
    public void Duration_Formats_SecondsOrMinutes()
    {
        PromQlBuilder.Duration(TimeSpan.FromSeconds(30)).ShouldBe("30s");
        PromQlBuilder.Duration(TimeSpan.FromMinutes(5)).ShouldBe("5m");
        PromQlBuilder.Duration(TimeSpan.FromSeconds(90)).ShouldBe("90s");
    }

    [Fact]
    public void EscapeLike_Wildcards_AreLiteral()
    {
        PrometheusPostgresTelemetryQuery.EscapeLike("100%_done\\").ShouldBe(@"100\%\_done\\");
    }
}
