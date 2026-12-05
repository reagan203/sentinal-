using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Sentinel.Infrastructure.Jobs;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;
using Sentinel.Worker;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Sentinel.IntegrationTests.Health;

/// <summary>
/// PL-02 slice B: /health/live and /health/ready on the API (JSON shape, Degraded vs Unhealthy) and the worker's
/// job-loop check.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class HealthEndpointTests(PostgresFixture postgres)
{
    private const string Unreachable = "http://127.0.0.1:1/";

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Live_NoDependenciesChecked_200HealthyEmptyChecks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory("Host=127.0.0.1;Port=1;Database=none;Username=x;Password=x;Timeout=2", Down());
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/live", ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        doc.RootElement.GetProperty("status").GetString().ShouldBe("Healthy");
        doc.RootElement.GetProperty("durationMs").ValueKind.ShouldBe(JsonValueKind.Number);
        doc.RootElement.GetProperty("checks").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Ready_AllDependenciesUp_200HealthyWithEachCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        using var prometheus = WireMockServer.Start();
        prometheus.Given(Request.Create().WithPath("/-/ready").UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody("Prometheus Server is Ready."));
        using var collector = WireMockServer.Start();
        collector.Given(Request.Create().WithPath("/").UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody("{\"status\":\"Server available\"}"));
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), new Dictionary<string, string?>
        {
            ["Sentinel:Prometheus:BaseUrl"] = prometheus.Url,
            ["Sentinel:Health:CollectorUrl"] = collector.Url + "/",
        });
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/ready", ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (status, checks) = await ReadAsync(response, ct);
        status.ShouldBe("Healthy");
        checks.Keys.Order().ShouldBe(["collector", "postgres", "prometheus"]);
        checks.Values.ShouldAllBe(c => c == "Healthy");
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Ready_PrometheusAndCollectorDown_200Degraded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), Down());
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/ready", ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (status, checks) = await ReadAsync(response, ct);
        status.ShouldBe("Degraded");
        checks["postgres"].ShouldBe("Healthy");
        checks["prometheus"].ShouldBe("Degraded");
        checks["collector"].ShouldBe("Degraded");
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Ready_PostgresDown_503Unhealthy_LegacyHealthStillOk()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory("Host=127.0.0.1;Port=1;Database=none;Username=x;Password=x;Timeout=2", Down());
        using var client = api.CreateClient();

        using var response = await client.GetAsync("/health/ready", ct);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var (status, checks) = await ReadAsync(response, ct);
        status.ShouldBe("Unhealthy");
        checks["postgres"].ShouldBe("Unhealthy");

        // The SRS /health stays a plain liveness alias.
        using var legacy = await client.GetAsync("/health", ct);
        legacy.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task JobLoop_BeforeStart_Unhealthy_AfterStart_Healthy()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = PostgresFixture.CreateFactory(await postgres.CreateMigratedDatabaseAsync());
        var options = new JobOptions { WorkerId = "health-test", Slots = 1, PollInterval = TimeSpan.FromMilliseconds(100) };
        var services = new ServiceCollection().BuildServiceProvider();
        var runner = new JobRunner(new JobQueue(factory, Options.Create(options)), services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options), new OpenGate(), [], Microsoft.Extensions.Logging.Abstractions.NullLogger<JobRunner>.Instance);
        var check = new JobLoopHealthCheck(runner, Options.Create(options));
        var context = new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("job-loop", check, HealthStatus.Unhealthy, ["ready"]),
        };

        (await check.CheckHealthAsync(context, ct)).Status.ShouldBe(HealthStatus.Unhealthy);

        await runner.StartAsync(ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            HealthCheckResult result;
            do
            {
                await Task.Delay(100, ct);
                result = await check.CheckHealthAsync(context, ct);
            }
            while (result.Status != HealthStatus.Healthy && DateTime.UtcNow < deadline);

            result.Status.ShouldBe(HealthStatus.Healthy);
        }
        finally
        {
            await runner.StopAsync(CancellationToken.None);
            runner.Dispose();
        }
    }

    [Theory]
    [Trait("Id", "PL-02")]
    [InlineData(null, 20, HealthStatus.Unhealthy)]
    [InlineData(2.0, 20, HealthStatus.Healthy)]
    [InlineData(29.0, 20, HealthStatus.Healthy)]   // limit = 1.5 x 20 s heartbeat (a busy slot only marks on heartbeat)
    [InlineData(31.0, 20, HealthStatus.Unhealthy)]
    [InlineData(9.0, 1, HealthStatus.Healthy)]     // floor of 10 s
    [InlineData(11.0, 1, HealthStatus.Unhealthy)]
    public void JobLoopAssess_SinceLastLoop_StatusByLimit(double? seconds, int heartbeatSeconds, HealthStatus expected)
    {
        var limit = JobLoopHealthCheck.Limit(new JobOptions { HeartbeatInterval = TimeSpan.FromSeconds(heartbeatSeconds) });
        var since = seconds is { } s ? TimeSpan.FromSeconds(s) : (TimeSpan?)null;

        JobLoopHealthCheck.Assess(since, limit, HealthStatus.Unhealthy).Status.ShouldBe(expected);
    }

    private static Dictionary<string, string?> Down() => new()
    {
        ["Sentinel:Prometheus:BaseUrl"] = Unreachable,
        ["Sentinel:Health:CollectorUrl"] = Unreachable,
    };

    private static async Task<(string Status, Dictionary<string, string> Checks)> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var checks = new Dictionary<string, string>();
        foreach (var c in doc.RootElement.GetProperty("checks").EnumerateArray())
        {
            c.GetProperty("durationMs").ValueKind.ShouldBe(JsonValueKind.Number);
            c.TryGetProperty("description", out _).ShouldBeTrue();
            checks[c.GetProperty("name").GetString()!] = c.GetProperty("status").GetString()!;
        }

        return (doc.RootElement.GetProperty("status").GetString()!, checks);
    }

    private sealed class OpenGate : IStartupGate
    {
        public Task WaitAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
