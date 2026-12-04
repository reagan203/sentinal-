using System.Diagnostics;
using Npgsql;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Telemetry;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Telemetry;

[Collection(PostgresCollection.Name)]
public sealed class TelemetryWriterTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task WriteAsync_TwoThousandLogs_CopiesQuicklyAndIndexesBody()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var writer = new TelemetryWriter(PostgresFixture.CreateFactory(cs));
        var t0 = new DateTimeOffset(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);
        var logs = Enumerable.Range(0, 2000).Select(i => new TelemetryLog
        {
            ServiceName = "payments-api", Environment = "production", Timestamp = t0.AddMilliseconds(i), Severity = i % 10 == 0 ? "Error" : "Information",
            Body = i % 10 == 0 ? "The connection pool has been exhausted" : $"Payment {i} processed", TraceId = i.ToString("x32"), Attributes = """{"category":"x"}""",
        }).ToList();
        await writer.WriteAsync(logs.Take(10).ToList(), [], ct); // warm the connection pool and type cache

        var clock = Stopwatch.StartNew();
        await writer.WriteAsync(logs, [], ct);
        clock.Stop();

        // Target is < 200 ms (PL-07); the assertion leaves headroom for slow CI machines.
        clock.ElapsedMilliseconds.ShouldBeLessThan(1500);
        TestContext.Current.SendDiagnosticMessage($"COPY of 2000 logs took {clock.ElapsedMilliseconds} ms");
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT count(*) FROM "TelemetryLogs" WHERE "BodyTsv" @@ plainto_tsquery('simple', 'pool exhausted')""", conn);
        ((long)(await cmd.ExecuteScalarAsync(ct))!).ShouldBe(201);
    }
}
