using Sentinel.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Jobs;

/// <summary>A job a worker claimed.</summary>
public sealed record ClaimedJob(Guid Id, string Kind, Guid? IncidentId, string? Payload, long FencingToken, int Attempts, string? TraceParent);

/// <summary>Outcome of a failed attempt.</summary>
public enum FailOutcome
{
    /// <summary>Fencing token stale: someone else owns the job now; nothing changed.</summary>
    LeaseLost,
    /// <summary>Queued again with a backoff NotBefore.</summary>
    Retrying,
    /// <summary>Out of attempts.</summary>
    Dead,
    /// <summary>Not retryable (e.g. no handler for the kind).</summary>
    Failed,
}

/// <summary>
/// All job-table SQL (PL-10). Every time comparison uses the database clock (now()), never the worker's
/// (deep-end O4), and every write after the claim is fenced on FencingToken (deep-end O2).
/// </summary>
public sealed class JobQueue(IDbContextFactory<SentinelDbContext> contexts, IOptions<JobOptions> options)
{
    /// <summary>Advisory lock key that serialises claims, so two workers cannot both start jobs of one incident.</summary>
    private const long ClaimLockKey = 0x5E471E1_0B5;

    private JobOptions Options => options.Value;

    /// <summary>
    /// Claims the oldest due job: Queued with NotBefore reached, or Running with an expired lease (its worker died).
    /// Skips incidents that already have a live Running job. Returns null when nothing is due.
    /// </summary>
    public async Task<ClaimedJob?> ClaimAsync(string owner, CancellationToken ct)
    {
        const string sql = """
            UPDATE "Jobs" SET
                "Status" = 'Running',
                "LeasedUntil" = now() + make_interval(secs => @lease),
                "LeaseOwner" = @owner,
                "FencingToken" = "FencingToken" + 1,
                "Attempts" = "Attempts" + 1
            WHERE "Id" = (
                SELECT j."Id" FROM "Jobs" j
                WHERE ((j."Status" = 'Queued' AND j."NotBefore" <= now())
                       OR (j."Status" = 'Running' AND j."LeasedUntil" < now() AND j."Attempts" < @max))
                  AND (j."IncidentId" IS NULL OR NOT EXISTS (
                        SELECT 1 FROM "Jobs" o
                        WHERE o."IncidentId" = j."IncidentId" AND o."Id" <> j."Id"
                          AND o."Status" = 'Running' AND o."LeasedUntil" >= now()))
                ORDER BY j."NotBefore", j."CreatedAt"
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "Kind", "IncidentId", "Payload"::text, "FencingToken", "Attempts", "TraceParent"
            """;

        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, tx))
        {
            lockCmd.Parameters.AddWithValue("key", ClaimLockKey);
            await lockCmd.ExecuteNonQueryAsync(ct);
        }

        ClaimedJob? claimed = null;
        await using (var cmd = new NpgsqlCommand(sql, connection, tx))
        {
            cmd.Parameters.AddWithValue("lease", Options.LeaseDuration.TotalSeconds);
            cmd.Parameters.AddWithValue("owner", owner);
            cmd.Parameters.AddWithValue("max", Options.MaxAttempts);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                claimed = new ClaimedJob(
                    reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetInt64(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6));
            }
        }

        await tx.CommitAsync(ct);
        return claimed;
    }

    /// <summary>Extends the lease. False = the lease was lost (another worker claimed the job): stop at once.</summary>
    public Task<bool> HeartbeatAsync(Guid id, long token, CancellationToken ct) => FencedAsync(
        """UPDATE "Jobs" SET "LeasedUntil" = now() + make_interval(secs => @lease) WHERE "Id" = @id AND "FencingToken" = @token AND "Status" = 'Running'""",
        id, token, cmd => cmd.Parameters.AddWithValue("lease", Options.LeaseDuration.TotalSeconds), ct);

    /// <summary>Marks the job Done and inserts its continuations in the same transaction. False = lease lost; nothing written.</summary>
    public async Task<bool> CompleteAsync(Guid id, long token, IReadOnlyList<PendingJob> continuations, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand(
            """UPDATE "Jobs" SET "Status" = 'Done', "CompletedAt" = now(), "LeasedUntil" = NULL WHERE "Id" = @id AND "FencingToken" = @token AND "Status" = 'Running'""",
            connection, tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("token", token);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1)
            {
                return false; // rolled back on dispose
            }
        }

        foreach (var next in continuations)
        {
            await InsertAsync(connection, tx, next, ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Records a failed attempt: retry with exponential backoff, or Dead after MaxAttempts, or Failed when not retryable.</summary>
    public async Task<FailOutcome> FailAsync(Guid id, long token, string error, bool retryable, CancellationToken ct)
    {
        const string sql = """
            UPDATE "Jobs" SET
                "Status" = CASE WHEN NOT @retryable THEN 'Failed' WHEN "Attempts" >= @max THEN 'Dead' ELSE 'Queued' END,
                "LastError" = @error,
                "NotBefore" = CASE WHEN @retryable AND "Attempts" < @max
                                   THEN now() + make_interval(secs => @base * power(2, "Attempts" - 1)) ELSE "NotBefore" END,
                "CompletedAt" = CASE WHEN NOT @retryable OR "Attempts" >= @max THEN now() END,
                "LeasedUntil" = NULL,
                "LeaseOwner" = NULL
            WHERE "Id" = @id AND "FencingToken" = @token AND "Status" = 'Running'
            RETURNING "Status"
            """;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        await using var cmd = new NpgsqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("token", token);
        cmd.Parameters.AddWithValue("retryable", retryable);
        cmd.Parameters.AddWithValue("max", Options.MaxAttempts);
        cmd.Parameters.AddWithValue("base", Options.RetryBaseDelay.TotalSeconds);
        cmd.Parameters.AddWithValue("error", error.Truncate(FieldLimits.JobError));
        var status = (string?)await cmd.ExecuteScalarAsync(ct);
        return status switch
        {
            null => FailOutcome.LeaseLost,
            "Queued" => FailOutcome.Retrying,
            "Dead" => FailOutcome.Dead,
            _ => FailOutcome.Failed,
        };
    }

    /// <summary>Graceful shutdown: hand the job back (Queued, due now) without spending an attempt.</summary>
    public Task<bool> ReleaseAsync(Guid id, long token, CancellationToken ct) => FencedAsync(
        """
        UPDATE "Jobs" SET "Status" = 'Queued', "LeasedUntil" = NULL, "LeaseOwner" = NULL, "NotBefore" = now(),
            "Attempts" = greatest("Attempts" - 1, 0)
        WHERE "Id" = @id AND "FencingToken" = @token AND "Status" = 'Running'
        """,
        id, token, null, ct);

    /// <summary>Running jobs whose lease expired after the last attempt are Dead (a job that keeps killing its worker).</summary>
    public async Task<int> BuryExpiredAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        await using var cmd = new NpgsqlCommand(
            """
            UPDATE "Jobs" SET "Status" = 'Dead', "CompletedAt" = now(), "LeasedUntil" = NULL,
                "LastError" = coalesce("LastError", 'Lease expired on the last attempt (worker died).')
            WHERE "Status" = 'Running' AND "LeasedUntil" < now() AND "Attempts" >= @max
            """, connection);
        cmd.Parameters.AddWithValue("max", Options.MaxAttempts);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Inserts a job. With an incident id, at most one Queued/Running job may exist (UX_Jobs_ActivePerIncident): the
    /// insert is skipped and the existing job's id returned.
    /// </summary>
    public async Task<Guid> EnqueueAsync(PendingJob job, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var id = await InsertAsync(connection, tx, job, ct);
            await tx.CommitAsync(ct);
            if (id is not null)
            {
                return id.Value;
            }
        }

        throw new InvalidOperationException($"Could not enqueue {job.Kind} for incident {job.IncidentId}: the active job kept changing.");
    }

    /// <summary>Inserts, or returns the active job of the same incident. Null only if that job finished in between (retry).</summary>
    internal static async Task<Guid?> InsertAsync(NpgsqlConnection connection, NpgsqlTransaction tx, PendingJob job, CancellationToken ct)
    {
        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO "Jobs" ("Id", "Kind", "IncidentId", "Payload", "NotBefore", "TraceParent", "Status", "FencingToken", "Attempts", "CreatedAt")
            VALUES (@id, @kind, @incident, CAST(@payload AS jsonb), coalesce(@notBefore, now()), @traceParent, 'Queued', 0, 0, now())
            ON CONFLICT ("IncidentId") WHERE "Status" IN ('Queued', 'Running') DO NOTHING
            RETURNING "Id"
            """, connection, tx))
        {
            cmd.Parameters.AddWithValue("id", job.Id);
            cmd.Parameters.AddWithValue("kind", job.Kind);
            cmd.Parameters.Add(new NpgsqlParameter("incident", NpgsqlDbType.Uuid) { Value = (object?)job.IncidentId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Text) { Value = (object?)job.Payload ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("notBefore", NpgsqlDbType.TimestampTz) { Value = (object?)job.NotBefore?.ToUniversalTime() ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("traceParent", NpgsqlDbType.Varchar) { Value = (object?)job.TraceParent ?? DBNull.Value });
            if (await cmd.ExecuteScalarAsync(ct) is Guid inserted)
            {
                return inserted;
            }
        }

        await using var existing = new NpgsqlCommand(
            """SELECT "Id" FROM "Jobs" WHERE "IncidentId" = @incident AND "Status" IN ('Queued', 'Running') LIMIT 1""", connection, tx);
        existing.Parameters.AddWithValue("incident", job.IncidentId!.Value);
        return await existing.ExecuteScalarAsync(ct) as Guid?;
    }

    private async Task<bool> FencedAsync(string sql, Guid id, long token, Action<NpgsqlCommand>? bind, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = await OpenAsync(db, ct);
        await using var cmd = new NpgsqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("token", token);
        bind?.Invoke(cmd);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    private static async Task<NpgsqlConnection> OpenAsync(SentinelDbContext db, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        return connection;
    }
}
