using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.GitHub;

/// <summary>
/// Intent records for external side effects (deep-end O1), table IdempotencyKeys. A caller locks the key, reads what
/// an earlier attempt already achieved, does only the missing steps, and saves progress after each one. The lock is a
/// Postgres session advisory lock, so two workers (or a retry racing the original) never run the same key at once.
/// </summary>
public sealed class IdempotencyStore(IDbContextFactory<SentinelDbContext> contexts, IClock clock)
{
    /// <summary>How long a second caller with the same key waits for the first one's GitHub calls to finish.</summary>
    private const int LockWaitSeconds = 300;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Takes the lock for <paramref name="key"/> and returns it with the stored progress ({} when new).</summary>
    public async Task<IdempotencyScope> BeginAsync(string key, string operation, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        try
        {
            await connection.OpenAsync(ct);
            await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@key, 0))", connection))
            {
                lockCmd.Parameters.AddWithValue("key", key);
                lockCmd.CommandTimeout = LockWaitSeconds;
                await lockCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO "IdempotencyKeys" ("Key", "Operation", "Result", "CreatedAt") VALUES (@key, @op, '{}'::jsonb, @now)
                ON CONFLICT ("Key") DO NOTHING
                """, connection))
            {
                insert.Parameters.AddWithValue("key", key);
                insert.Parameters.AddWithValue("op", operation);
                insert.Parameters.AddWithValue("now", clock.UtcNow);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await using var select = new NpgsqlCommand("""SELECT "Result"::text FROM "IdempotencyKeys" WHERE "Key" = @key""", connection);
            select.Parameters.AddWithValue("key", key);
            var text = (string?)await select.ExecuteScalarAsync(ct) ?? "{}";
            var progress = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text, Json) ?? [];
            return new IdempotencyScope(key, connection, progress);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

/// <summary>A locked idempotency key. Dispose releases the lock.</summary>
public sealed class IdempotencyScope : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlConnection _connection;
    private readonly Dictionary<string, JsonElement> _progress;

    internal IdempotencyScope(string key, NpgsqlConnection connection, Dictionary<string, JsonElement> progress)
    {
        Key = key;
        _connection = connection;
        _progress = progress;
    }

    public string Key { get; }

    public string? GetString(string name) => _progress.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public long? GetInt64(string name) => _progress.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

    /// <summary>Records one more completed step; earlier steps stay.</summary>
    public async Task SetAsync(IReadOnlyDictionary<string, object> values, CancellationToken ct)
    {
        foreach (var (name, value) in values)
        {
            _progress[name] = JsonSerializer.SerializeToElement(value, Json);
        }

        await using var update = new NpgsqlCommand("""UPDATE "IdempotencyKeys" SET "Result" = CAST(@result AS jsonb) WHERE "Key" = @key""", _connection);
        update.Parameters.AddWithValue("key", Key);
        update.Parameters.AddWithValue("result", JsonSerializer.Serialize(_progress, Json));
        await update.ExecuteNonQueryAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(@key, 0))", _connection);
            unlock.Parameters.AddWithValue("key", Key);
            await unlock.ExecuteNonQueryAsync();
        }
        finally
        {
            await _connection.DisposeAsync(); // closing the session releases the lock in any case
        }
    }
}
