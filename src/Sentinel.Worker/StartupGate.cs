using Microsoft.EntityFrameworkCore;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Worker;

/// <summary>Runs once after the gate opens and before the first claim (e.g. seeding recurring jobs).</summary>
public interface IWorkerStartupTask
{
    Task RunAsync(CancellationToken ct);
}

/// <summary>Blocks the job runner until it is safe to claim.</summary>
public interface IStartupGate
{
    Task WaitAsync(CancellationToken ct);
}

/// <summary>
/// Deep-end R4: the worker must not claim before the schema exists. The API container runs "migrate" first; this
/// gate waits until the database is reachable and has no pending migrations, which is what the API's readiness
/// would have told us, without coupling the worker to the API being up.
/// </summary>
public sealed partial class MigratedDatabaseGate(IDbContextFactory<SentinelDbContext> contexts, ILogger<MigratedDatabaseGate> logger) : IStartupGate
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    public async Task WaitAsync(CancellationToken ct)
    {
        var logged = false;
        while (true)
        {
            try
            {
                await using var db = await contexts.CreateDbContextAsync(ct);
                var pending = (await db.Database.GetPendingMigrationsAsync(ct)).Count();
                if (pending == 0)
                {
                    return;
                }

                if (!logged)
                {
                    LogPending(logger, pending);
                    logged = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!logged)
                {
                    LogUnreachable(logger, ex.Message);
                    logged = true;
                }
            }

            await Task.Delay(RetryInterval, ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waiting for {Pending} pending migration(s); run 'Sentinel.Api migrate' (the API container does this on start)")]
    private static partial void LogPending(ILogger logger, int pending);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waiting for the database: {Error}")]
    private static partial void LogUnreachable(ILogger logger, string error);
}
