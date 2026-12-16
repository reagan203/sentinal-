using Npgsql;
using PaymentsApi.Telemetry;

namespace PaymentsApi.Data;

/// <summary>
/// The two connection pools. Payments use Npgsql's defaults (100 connections, 15 s wait) unless the
/// connection string says otherwise, so a leak ends in Npgsql's real "pool has been exhausted" error
/// (deep-end T4). Health checks get a tiny separate pool, so /health reports whether the database is
/// reachable even while the payments pool is exhausted.
/// </summary>
public static class PaymentsDatabase
{
    public const string ConnectionStringName = "Payments";

    public static void AddPaymentsDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' is missing. Set ConnectionStrings__{ConnectionStringName}.");
        }

        // Unique per app instance so the pool monitor only counts this pool's connections.
        var poolName = $"payments-{Guid.NewGuid():N}"[..17];
        var maxPoolSize = new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize;

        var payments = new NpgsqlDataSourceBuilder(connectionString) { Name = poolName };
        payments.ConfigureTracing(tracing => tracing
            .EnablePhysicalOpenTracing(false)
            // Payment traffic only: the start-up CREATE TABLE is not something Sentinel should reason about.
            .ConfigureCommandFilter(command => Operation(command.CommandText) is not ("CREATE" or "ALTER" or "DROP"))
            .ConfigureCommandSpanNameProvider(SpanName)
            .ConfigureCommandEnrichmentCallback((activity, command) =>
                activity.SetTag("db.operation.name", Operation(command.CommandText))));

        services.AddSingleton(payments.Build());
        services.AddSingleton(new PoolMonitor(poolName, maxPoolSize));
        services.AddSingleton(new HealthDatabase(BuildHealthSource(connectionString)));
    }

    private static NpgsqlDataSource BuildHealthSource(string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            MaxPoolSize = 2,
            Timeout = 2,
            CommandTimeout = 2,
        };
        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = "payments-health" };
        // Probes every 2 s would drown the payment traces Sentinel reads.
        builder.ConfigureTracing(tracing => tracing.EnablePhysicalOpenTracing(false).ConfigureCommandFilter(_ => false));
        return builder.Build();
    }

    // "INSERT INTO payments (...)" becomes "INSERT payments", the span name in the golden fixture.
    private static string SpanName(NpgsqlCommand command)
    {
        var operation = Operation(command.CommandText);
        var words = command.CommandText.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
        return operation == "INSERT" && words.Length > 2 && words[1].Equals("INTO", StringComparison.OrdinalIgnoreCase)
            ? $"INSERT {words[2]}"
            : operation;
    }

    private static string Operation(string commandText)
    {
        var trimmed = commandText.AsSpan().TrimStart();
        var end = trimmed.IndexOfAny(' ', '\n', '\t');
        return (end < 0 ? trimmed : trimmed[..end]).ToString().ToUpperInvariant();
    }
}

/// <summary>Wraps the health pool so it cannot be injected where the payments pool is expected.</summary>
public sealed class HealthDatabase(NpgsqlDataSource dataSource) : IAsyncDisposable
{
    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            await using var command = dataSource.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
