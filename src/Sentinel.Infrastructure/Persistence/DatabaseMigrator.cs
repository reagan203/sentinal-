using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>
/// Run-once migrations (deep-end R4): only `Sentinel.Api migrate` calls this, never normal startup. A Postgres
/// advisory lock serialises concurrent migrators.
/// </summary>
public static class DatabaseMigrator
{
    private const long AdvisoryLockKey = 7_212_026_1042;

    public static async Task MigrateAsync(SentinelDbContext db, ILogger logger, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        try
        {
            await using (var lockCmd = new NpgsqlCommand($"SELECT pg_advisory_lock({AdvisoryLockKey})", connection))
            {
                await lockCmd.ExecuteNonQueryAsync(ct);
            }

            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            logger.LogInformation("Applying {Count} pending migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await db.Database.MigrateAsync(ct);
            logger.LogInformation("Database is up to date");
        }
        finally
        {
            await using var unlock = new NpgsqlCommand($"SELECT pg_advisory_unlock({AdvisoryLockKey})", connection);
            await unlock.ExecuteNonQueryAsync(CancellationToken.None);
            await connection.CloseAsync();
        }
    }
}
