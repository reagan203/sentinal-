using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Worker.Jobs;

/// <summary>Sentinel:Jobs:Prune.</summary>
public sealed class PruneOptions
{
    public const string SectionName = "Sentinel:Jobs:Prune";

    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(6);

    public int BatchSize { get; set; } = 5000;

    /// <summary>Pause between batches so ingest is not starved (deep-end R3).</summary>
    public TimeSpan BatchPause { get; set; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan Every { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// "telemetry.prune" (deep-end R3): deletes TelemetryLogs and TelemetrySpans older than 6 h in batches, then
/// schedules itself again 10 minutes later as a continuation (inserted only if this run completes).
/// </summary>
public sealed partial class TelemetryPruneHandler(
    IDbContextFactory<SentinelDbContext> contexts,
    Microsoft.Extensions.Options.IOptions<PruneOptions> options,
    ILogger<TelemetryPruneHandler> logger) : IJobHandler
{
    public string Kind => JobKinds.TelemetryPrune;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var o = options.Value;
        var logs = await PruneAsync(PruneLogsSql, o, ct);
        var spans = await PruneAsync(PruneSpansSql, o, ct);
        LogPruned(logger, logs, spans);
        context.Then(Kind, notBefore: DateTimeOffset.UtcNow + o.Every);
    }

    /// <summary>Makes sure one prune chain exists (call at worker start). Serialised with an advisory lock across workers.</summary>
    public static async Task EnsureScheduledAsync(IDbContextFactory<SentinelDbContext> contexts, CancellationToken ct, string jobKind = JobKinds.TelemetryPrune)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT pg_advisory_xact_lock(hashtext(@kind));
            INSERT INTO "Jobs" ("Id", "Kind", "Status", "NotBefore", "FencingToken", "Attempts", "CreatedAt")
            SELECT gen_random_uuid(), @kind, 'Queued', now(), 0, 0, now()
            WHERE NOT EXISTS (SELECT 1 FROM "Jobs" WHERE "Kind" = @kind AND "Status" IN ('Queued', 'Running'));
            """, connection, tx);
        cmd.Parameters.AddWithValue("kind", jobKind);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private const string PruneLogsSql = """
        DELETE FROM "TelemetryLogs" WHERE "Id" IN (
            SELECT "Id" FROM "TelemetryLogs" WHERE "Timestamp" < now() - make_interval(secs => {0}) LIMIT {1})
        """;

    private const string PruneSpansSql = """
        DELETE FROM "TelemetrySpans" WHERE "Id" IN (
            SELECT "Id" FROM "TelemetrySpans" WHERE "StartTime" < now() - make_interval(secs => {0}) LIMIT {1})
        """;

    private async Task<long> PruneAsync(string sql, PruneOptions o, CancellationToken ct)
    {
        long total = 0;
        while (true)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var deleted = await db.Database.ExecuteSqlRawAsync(sql, [o.Retention.TotalSeconds, o.BatchSize], ct);
            total += deleted;
            if (deleted < o.BatchSize)
            {
                return total;
            }

            await Task.Delay(o.BatchPause, ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Pruned {Logs} log rows and {Spans} span rows older than the retention window")]
    private static partial void LogPruned(ILogger logger, long logs, long spans);
}

/// <summary>Seeds the prune chain at worker start.</summary>
public sealed class SchedulePruneOnStart(IDbContextFactory<SentinelDbContext> contexts) : IWorkerStartupTask
{
    public Task RunAsync(CancellationToken ct) => TelemetryPruneHandler.EnsureScheduledAsync(contexts, ct);
}
