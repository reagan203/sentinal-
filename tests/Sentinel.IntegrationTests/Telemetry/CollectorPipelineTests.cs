using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Telemetry;

/// <summary>The real Collector image with the repo's deploy/otel-collector.yaml, in front of the API and Prometheus.</summary>
[Collection(PostgresCollection.Name)]
public sealed class CollectorPipelineTests(PostgresFixture postgres)
{
    // Same pinned tags as docker-compose.dev.yml.
    private const string CollectorImage = "otel/opentelemetry-collector-contrib:0.166.0";
    private const string PrometheusImage = "prom/prometheus:v3.16.0";

    // Not "localhost": it resolves to ::1 first, and Docker Desktop's IPv6 port mapping can accept nothing for 21 s.
    private const string Loopback = "127.0.0.1";

    [Fact]
    [Trait("Id", "PL-T06")]
    [Trait("Category", "Integration")]
    public async Task CollectorLog_ForwardedToApi_IsInPostgresWithinFiveSeconds()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var port = FreePort();
        await using var api = new SentinelApiFactory(cs);
        api.UseKestrel(port);
        api.StartServer();
        await TestcontainersSettings.ExposeHostPortsAsync((ushort)port, ct);

        await using var collector = Collector($"http://host.testcontainers.internal:{port}").Build();
        await collector.StartAsync(ct);

        var traceId = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray());
        var nanos = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var body = $$$"""
            {"resourceLogs":[{"resource":{"attributes":[
              {"key":"service.name","value":{"stringValue":"payments-api"}},
              {"key":"deployment.environment","value":{"stringValue":"production"}}]},
             "scopeLogs":[{"logRecords":[{"timeUnixNano":"{{{nanos}}}","severityNumber":17,"severityText":"Error",
               "body":{"stringValue":"pool exhausted, Password=hunter2"},"traceId":"{{{traceId}}}","spanId":"39cc50021183ad52"}]}]}]}
            """;
        using var http = new HttpClient();
        var sent = Stopwatch.StartNew();
        using var response = await http.PostAsync($"http://{Loopback}:{collector.GetMappedPublicPort(4318)}/v1/logs",
            new StringContent(body, Encoding.UTF8, "application/json"), ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        (string Service, string Body)? row = null;
        while (sent.Elapsed < TimeSpan.FromSeconds(5) && row is null)
        {
            row = await FindLogAsync(cs, traceId, ct);
            if (row is null)
            {
                await Task.Delay(250, ct);
            }
        }

        row.ShouldNotBeNull($"log with trace id {traceId} not in Postgres after {sent.Elapsed.TotalSeconds:F1} s");
        row.Value.Service.ShouldBe("payments-api");
        row.Value.Body.ShouldNotContain("hunter2");
    }

    [Fact]
    [Trait("Id", "PL-T09")]
    [Trait("Category", "Integration")]
    public async Task OtlpMetrics_ThroughCollector_ArePromQueryableWithServiceNameLabel()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct);
        await using var collector = Collector("http://sentinel.invalid:8080", network).Build();
        await using var prometheus = new ContainerBuilder(PrometheusImage)
            .WithNetwork(network)
            .WithResourceMapping(File.ReadAllBytes(RepoPaths.File("deploy", "prometheus.yml")), FilePath.Of("/etc/prometheus/prometheus.yml"))
            .WithPortBinding(9090, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9090).ForPath("/-/ready")))
            .Build();
        await collector.StartAsync(ct);
        await prometheus.StartAsync(ct);

        using var meter = new Meter("PaymentsApi.Test");
        var duration = meter.CreateHistogram<double>("http.server.request.duration", "s");
        meter.CreateObservableGauge("db.pool.connections_in_use", () => 17, "{connection}");
        using var provider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("payments-api").AddAttributes([new("deployment.environment", "production")]))
            .AddMeter(meter.Name)
            .AddOtlpExporter((exporter, reader) =>
            {
                exporter.Endpoint = new Uri($"http://{Loopback}:{collector.GetMappedPublicPort(4318)}/v1/metrics");
                exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
                reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 1000;
            })
            .Build();

        using var http = new HttpClient { BaseAddress = new Uri($"http://{Loopback}:{prometheus.GetMappedPublicPort(9090)}") };
        string[] queries =
        [
            """http_server_request_duration_seconds_count{service_name="payments-api"}""",
            """db_pool_connections_in_use{service_name="payments-api"}""",
        ];
        var found = new HashSet<string>();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && found.Count < queries.Length)
        {
            duration.Record(0.120, new KeyValuePair<string, object?>("http.route", "/payments"), new("http.response.status_code", 200));
            foreach (var q in queries.Where(q => !found.Contains(q)))
            {
                if (await HasDataAsync(http, q, ct))
                {
                    found.Add(q);
                }
            }

            if (found.Count < queries.Length)
            {
                await Task.Delay(1000, ct);
            }
        }

        found.ShouldBe(queries, ignoreOrder: true, $"Prometheus returned no data within 30 s for: {string.Join(", ", queries.Except(found))}");
    }

    private static ContainerBuilder Collector(string ingestUrl, DotNet.Testcontainers.Networks.INetwork? network = null)
    {
        var builder = new ContainerBuilder(CollectorImage)
            .WithResourceMapping(File.ReadAllBytes(RepoPaths.File("deploy", "otel-collector.yaml")), FilePath.Of("/etc/otelcol-contrib/otel-collector.yaml"))
            .WithCommand("--config=/etc/otelcol-contrib/otel-collector.yaml")
            .WithEnvironment("SENTINEL_INGEST_URL", ingestUrl)
            .WithEnvironment("COLLECTOR_TOKEN", SentinelApiFactory.CollectorToken)
            .WithPortBinding(4318, true)
            .WithPortBinding(13133, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(13133).ForPath("/")));
        return network is null ? builder : builder.WithNetwork(network).WithNetworkAliases("otel-collector");
    }

    private static async Task<bool> HasDataAsync(HttpClient http, string query, CancellationToken ct)
    {
        using var response = await http.GetAsync($"/api/v1/query?query={Uri.EscapeDataString(query)}", ct);
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("data").GetProperty("result").GetArrayLength() > 0;
    }

    private static async Task<(string Service, string Body)?> FindLogAsync(string cs, string traceId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT "ServiceName", "Body" FROM "TelemetryLogs" WHERE "TraceId" = @t""", conn);
        cmd.Parameters.AddWithValue("t", traceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
