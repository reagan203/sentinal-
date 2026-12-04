using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Telemetry;

[Collection(PostgresCollection.Name)]
public sealed class IngestApiTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Id", "PL-T07")]
    [Trait("Category", "Integration")]
    public async Task PostTraces_SampleFixture_StoresParentLinksAndDurations()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateCollectorClient();
        var body = await File.ReadAllTextAsync(RepoPaths.File("fixtures", "otlp", "traces-sample.json"), ct);
        var expected = ExpectedSpans(body);

        using var response = await client.PostAsync("/api/v1/ingest/otlp/traces", new StringContent(body, Encoding.UTF8, "application/json"), ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("partialSuccess").EnumerateObject().ShouldBeEmpty();
        }

        var stored = await ReadSpansAsync(cs, ct);
        stored.Count.ShouldBe(expected.Count);
        foreach (var (spanId, e) in expected)
        {
            var s = stored[spanId];
            s.TraceId.ShouldBe(e.TraceId);
            s.ParentSpanId.ShouldBe(e.ParentSpanId);
            s.DurationMs.ShouldBe(e.DurationMs, 0.001);
            s.ServiceName.ShouldBe("payments-api");
        }

        // Every non-root span's parent exists in the same trace.
        foreach (var child in stored.Values.Where(s => s.ParentSpanId is not null))
        {
            stored.ShouldContainKey(child.ParentSpanId!);
            stored[child.ParentSpanId!].TraceId.ShouldBe(child.TraceId);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PostLogs_GzipSample_StoresRedactedRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateCollectorClient();
        var raw = await File.ReadAllBytesAsync(RepoPaths.File("fixtures", "otlp", "logs-sample.json"), ct);
        using var gz = new MemoryStream();
        await using (var zip = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
        {
            await zip.WriteAsync(raw, ct);
        }

        var content = new ByteArrayContent(gz.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        using var response = await client.PostAsync("/api/v1/ingest/otlp/logs", content, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT count(*), count(*) FILTER (WHERE "Body" ~* 'bearer [a-z0-9]{8}' OR "Body" ~* 'password=[^*]'), count("TraceId") FROM "TelemetryLogs" """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        reader.GetInt64(0).ShouldBe(20);
        reader.GetInt64(1).ShouldBe(0, "secrets must be redacted before storage");
        reader.GetInt64(2).ShouldBeGreaterThan(0);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PostLogs_WithoutOrWrongToken_Returns401ProblemJson()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var anonymous = api.CreateClient();
        using var wrong = api.CreateClient();
        wrong.DefaultRequestHeaders.Authorization = new("Bearer", "not-the-token-0123456789");

        foreach (var client in new[] { anonymous, wrong })
        {
            using var response = await client.PostAsync("/api/v1/ingest/otlp/logs", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PostLogs_NonJsonContentType_Returns415ProblemJson()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateCollectorClient();
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");

        using var response = await client.PostAsync("/api/v1/ingest/otlp/logs", content, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    private sealed record SpanRow(string TraceId, string? ParentSpanId, double DurationMs, string ServiceName);

    private static Dictionary<string, SpanRow> ExpectedSpans(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<string, SpanRow>();
        foreach (var rs in doc.RootElement.GetProperty("resourceSpans").EnumerateArray())
        {
            foreach (var ss in rs.GetProperty("scopeSpans").EnumerateArray())
            {
                foreach (var span in ss.GetProperty("spans").EnumerateArray())
                {
                    var start = ulong.Parse(span.GetProperty("startTimeUnixNano").GetString()!, CultureInfo.InvariantCulture);
                    var end = ulong.Parse(span.GetProperty("endTimeUnixNano").GetString()!, CultureInfo.InvariantCulture);
                    var parent = span.TryGetProperty("parentSpanId", out var p) && !string.IsNullOrEmpty(p.GetString()) ? p.GetString() : null;
                    result[span.GetProperty("spanId").GetString()!] = new(span.GetProperty("traceId").GetString()!, parent, (end - start) / 1_000_000.0, "payments-api");
                }
            }
        }

        return result;
    }

    private static async Task<Dictionary<string, SpanRow>> ReadSpansAsync(string cs, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT "SpanId", "TraceId", "ParentSpanId", "DurationMs", "ServiceName" FROM "TelemetrySpans" """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new Dictionary<string, SpanRow>();
        while (await reader.ReadAsync(ct))
        {
            rows[reader.GetString(0)] = new(reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetDouble(3), reader.GetString(4));
        }

        return rows;
    }
}
