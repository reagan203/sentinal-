using Npgsql;

namespace PaymentsApi.Data;

/// <summary>
/// Creates the payments table on start-up. The database may still be starting, so it retries for
/// PAYMENTS_STARTUP_DB_WAIT_SECONDS (default 30). If the database never answers, the app still starts:
/// /health then reports the database as down instead of the container crash-looping.
/// </summary>
public sealed partial class SchemaInitializer(
    NpgsqlDataSource dataSource,
    IConfiguration configuration,
    ILogger<SchemaInitializer> logger) : IHostedService
{
    public const string WaitKey = "PAYMENTS_STARTUP_DB_WAIT_SECONDS";

    private const string CreateTable = """
        CREATE TABLE IF NOT EXISTS payments (
            id uuid PRIMARY KEY,
            amount numeric(18, 2) NOT NULL,
            currency char(3) NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        )
        """;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromSeconds(configuration.GetValue(WaitKey, 30));
        var deadline = DateTimeOffset.UtcNow + wait;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var command = dataSource.CreateCommand(CreateTable);
                await command.ExecuteNonQueryAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException && DateTimeOffset.UtcNow < deadline)
            {
                LogWaiting(attempt, ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                LogGaveUp(ex);
                return;
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Waiting for the payments database (attempt {Attempt}, {Reason})")]
    private partial void LogWaiting(int attempt, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payments database unreachable at start-up; the schema was not created")]
    private partial void LogGaveUp(Exception exception);
}
