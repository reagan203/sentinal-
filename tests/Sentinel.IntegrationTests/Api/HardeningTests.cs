using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Api;

/// <summary>PL-19: rate limits (PL-T41), request budgets, CORS, security headers, startup secret check, canary scan.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class HardeningTests(PostgresFixture postgres)
{
    private const string WebhookSecret = "test-webhook-secret-0123456789";
    private const string Canary = "ghp_canary0000000000000000000000000000";

    [Fact]
    [Trait("Id", "PL-T41")]
    public async Task Login_31RequestsInAMinute_31stIs429WithRetryAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClient();

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < Hardening.LoginPerMinute + 1; i++)
        {
            last?.Dispose();
            last = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@test.local", password = "wrong-password" }, ct);
            statuses.Add(last.StatusCode);
        }

        statuses.Take(Hardening.LoginPerMinute).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        last!.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        last.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        int.Parse(last.Headers.GetValues("Retry-After").Single()).ShouldBeInRange(1, 60);
    }

    [Fact]
    [Trait("Id", "PL-T41")]
    public async Task Webhook_31BadSignatures_31stIs429_SignedBurstStillAccepted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), new Dictionary<string, string?> { ["Sentinel:GitHub:WebhookSecret"] = WebhookSecret });
        using var client = api.CreateClient();

        var bad = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < Hardening.WebhookBadSignaturePerMinute + 1; i++)
        {
            last?.Dispose();
            last = await client.SendAsync(Webhook("{}", $"bad-{i}", "sha256=" + new string('0', 64)), ct);
            bad.Add(last.StatusCode);
        }

        bad.Take(Hardening.WebhookBadSignaturePerMinute).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        last!.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        last.Headers.Contains("Retry-After").ShouldBeTrue();

        // Same client IP, right after: a burst of 40 signed deliveries (one cd run sends 20+) is not limited.
        for (var i = 0; i < 40; i++)
        {
            var body = $$"""{"action":"completed","n":{{i}}}""";
            using var ok = await client.SendAsync(Webhook(body, $"good-{i}", GitHubWebhookSignature.Sign(WebhookSecret, Encoding.UTF8.GetBytes(body))), ct);
            ok.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }
    }

    [Fact]
    [Trait("Id", "PL-T41")]
    public async Task Responses_SecurityHeadersCorsAndBodyLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClient();

        using var health = await client.GetAsync("/health", ct);
        health.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
        health.Headers.GetValues("X-Frame-Options").Single().ShouldBe("DENY");
        health.Headers.GetValues("Referrer-Policy").Single().ShouldBe("no-referrer");

        using var allowed = await client.SendAsync(Preflight("http://localhost:5173"), ct);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").Single().ShouldBe("http://localhost:5173");
        allowed.Headers.GetValues("Access-Control-Allow-Credentials").Single().ShouldBe("true");
        using var denied = await client.SendAsync(Preflight("https://evil.example"), ct);
        denied.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();

    }

    [Fact]
    [Trait("Id", "PL-T41")]
    public async Task Kestrel_BodyOver1MbOnOrdinaryRoute_413_IngestAccepts2Mb()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        api.UseKestrel(0); // body limits are a Kestrel feature; TestServer does not apply them
        api.StartServer();
        var baseUrl = api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()
            .Replace("[::]", "127.0.0.1", StringComparison.Ordinal).Replace("localhost", "127.0.0.1", StringComparison.Ordinal);
        using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", api.TokenFor(Domain.UserRole.Approver));
        var big = new string('x', (int)Hardening.MaxRequestBodyBytes + 1024);

        using var tooLarge = await client.PostAsync("/api/v1/incidents", new StringContent($$"""{"title":"{{big}}"}""", Encoding.UTF8, "application/json"), ct);
        tooLarge.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        using var collector = new HttpClient { BaseAddress = new Uri(baseUrl) };
        collector.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.CollectorToken);
        var padding = new string(' ', 2 * 1024 * 1024);
        using var ingest = await collector.PostAsync("/api/v1/ingest/otlp/logs", new StringContent("{\"resourceLogs\":[]}" + padding, Encoding.UTF8, "application/json"), ct);
        ingest.StatusCode.ShouldNotBe(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Startup_DemoWithExampleJwtKey_Refuses_DemoWithRealKeys_Starts()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using (var refused = new SentinelApiFactory(cs, new Dictionary<string, string?> { ["SENTINEL_JWT_KEY"] = ExampleSecrets.Values["SENTINEL_JWT_KEY"] }, environment: "Demo"))
        {
            var ex = Should.Throw<InvalidOperationException>(() => refused.CreateClient());
            ex.Message.ShouldContain("SENTINEL_JWT_KEY");
        }

        await using var started = new SentinelApiFactory(cs, environment: "Demo");
        using var client = started.CreateClient();
        (await client.GetAsync("/health", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// NFR-S3 canary: plant a GitHub-token-shaped canary in a PaymentsApi log line, a span attribute and a log
    /// attribute, ingest them through the real API, then scan every text and JSON column in the database and the
    /// API's own log output. WebhookDeliveries.Payload is excluded: it keeps GitHub's signed bytes (docs/security.md).
    /// </summary>
    [Fact]
    [Trait("Id", "NFR-S3")]
    public async Task Canary_IngestedThroughApi_FoundNowhereInDatabaseOrLogs()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        await using var factory = new SentinelApiFactory(cs);
        await using var api = factory.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        using var collector = api.CreateClient();
        collector.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.CollectorToken);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;

        var logBody = $$$"""
            {"resourceLogs":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"payments-api"}},{"key":"deployment.environment","value":{"stringValue":"production"}}]},
              "scopeLogs":[{"logRecords":[{"timeUnixNano":"{{{now}}}","severityText":"Error","body":{"stringValue":"charge failed; upstream rejected token {{{Canary}}}"},
                "attributes":[{"key":"http.request.header.authorization","value":{"stringValue":"Bearer {{{Canary}}}"}},{"key":"github.token","value":{"stringValue":"{{{Canary}}}"}}]}]}]}]}
            """;
        var traceBody = $$$"""
            {"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"payments-api"}}]},
              "scopeSpans":[{"spans":[{"traceId":"0af7651916cd43dd8448eb211c80319c","spanId":"b7ad6b7169203331","name":"POST /payments","kind":2,
                "startTimeUnixNano":"{{{now}}}","endTimeUnixNano":"{{{now + 5_000_000}}}","attributes":[{"key":"db.statement","value":{"stringValue":"UPDATE keys SET v='{{{Canary}}}'"}}]}]}]}]}
            """;

        (await collector.PostAsync("/api/v1/ingest/otlp/logs", new StringContent(logBody, Encoding.UTF8, "application/json"), ct)).IsSuccessStatusCode.ShouldBeTrue();
        (await collector.PostAsync("/api/v1/ingest/otlp/traces", new StringContent(traceBody, Encoding.UTF8, "application/json"), ct)).IsSuccessStatusCode.ShouldBeTrue();
        (await CountRowsAsync(cs, "TelemetryLogs", ct)).ShouldBe(1);   // the canary was stored, redacted
        (await CountRowsAsync(cs, "TelemetrySpans", ct)).ShouldBe(1);

        (await ScanDatabaseAsync(cs, "canary0000", ct)).ShouldBeEmpty();
        logs.Messages.Where(m => m.Contains("canary0000", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    /// <summary>Every text, varchar, json and jsonb column of every table, except the raw webhook payload.</summary>
    private static async Task<List<string>> ScanDatabaseAsync(string cs, string needle, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        var columns = new List<(string Table, string Column)>();
        await using (var list = new NpgsqlCommand(
            """
            SELECT table_name, column_name FROM information_schema.columns
            WHERE table_schema = 'public' AND data_type IN ('text', 'character varying', 'json', 'jsonb')
              AND NOT (table_name = 'WebhookDeliveries' AND column_name = 'Payload')
            """, conn))
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        columns.Select(c => c.Table).ShouldContain("Evidence");
        columns.Select(c => c.Table).ShouldContain("AgentRuns");
        columns.Select(c => c.Table).ShouldContain("ValidationRuns");
        var hits = new List<string>();
        foreach (var (table, column) in columns)
        {
            await using var cmd = new NpgsqlCommand($"""SELECT count(*) FROM "{table}" WHERE "{column}"::text LIKE '%' || @n || '%'""", conn);
            cmd.Parameters.AddWithValue("n", needle);
            if ((long)(await cmd.ExecuteScalarAsync(ct))! > 0)
            {
                hits.Add($"{table}.{column}");
            }
        }

        return hits;
    }

    private static async Task<long> CountRowsAsync(string cs, string table, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"""SELECT count(*) FROM "{table}" """, conn);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static HttpRequestMessage Webhook(string body, string delivery, string signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/github") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-GitHub-Event", "ping");
        request.Headers.Add("X-GitHub-Delivery", delivery);
        request.Headers.Add("X-Hub-Signature-256", signature);
        return request;
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/incidents");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        return request;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
        }
    }
}
