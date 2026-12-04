using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Telemetry;

/// <summary>Bulk writer for ingested logs and spans.</summary>
public interface ITelemetryWriter
{
    Task WriteAsync(IReadOnlyList<TelemetryLog> logs, IReadOnlyList<TelemetrySpan> spans, CancellationToken ct);
}

/// <summary>Binary COPY into TelemetryLogs / TelemetrySpans, one transaction per call (PL-07; 2,000 rows well under 200 ms).</summary>
public sealed class TelemetryWriter(IDbContextFactory<SentinelDbContext> contexts) : ITelemetryWriter
{
    public async Task WriteAsync(IReadOnlyList<TelemetryLog> logs, IReadOnlyList<TelemetrySpan> spans, CancellationToken ct)
    {
        if (logs.Count == 0 && spans.Count == 0)
        {
            return;
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        if (logs.Count > 0)
        {
            await using var copy = await connection.BeginBinaryImportAsync(
                """COPY "TelemetryLogs" ("ServiceName", "Environment", "Timestamp", "Severity", "Body", "TraceId", "SpanId", "Attributes") FROM STDIN (FORMAT BINARY)""", ct);
            foreach (var log in logs)
            {
                await copy.StartRowAsync(ct);
                await copy.WriteAsync(log.ServiceName, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(log.Environment, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(log.Timestamp.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct);
                await copy.WriteAsync(log.Severity, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(log.Body, NpgsqlDbType.Text, ct);
                await WriteNullableAsync(copy, log.TraceId, ct);
                await WriteNullableAsync(copy, log.SpanId, ct);
                await copy.WriteAsync(log.Attributes, NpgsqlDbType.Jsonb, ct);
            }

            await copy.CompleteAsync(ct);
        }

        if (spans.Count > 0)
        {
            await using var copy = await connection.BeginBinaryImportAsync(
                """COPY "TelemetrySpans" ("TraceId", "SpanId", "ParentSpanId", "ServiceName", "Name", "StartTime", "DurationMs", "Status", "Attributes") FROM STDIN (FORMAT BINARY)""", ct);
            foreach (var span in spans)
            {
                await copy.StartRowAsync(ct);
                await copy.WriteAsync(span.TraceId, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(span.SpanId, NpgsqlDbType.Varchar, ct);
                await WriteNullableAsync(copy, span.ParentSpanId, ct);
                await copy.WriteAsync(span.ServiceName, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(span.Name, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(span.StartTime.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct);
                await copy.WriteAsync(span.DurationMs, NpgsqlDbType.Double, ct);
                await copy.WriteAsync(span.Status, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(span.Attributes, NpgsqlDbType.Jsonb, ct);
            }

            await copy.CompleteAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static Task WriteNullableAsync(NpgsqlBinaryImporter copy, string? value, CancellationToken ct) =>
        value is null ? copy.WriteNullAsync(ct) : copy.WriteAsync(value, NpgsqlDbType.Varchar, ct);
}
