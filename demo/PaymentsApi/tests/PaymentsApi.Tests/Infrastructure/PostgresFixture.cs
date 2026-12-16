using Npgsql;
using Testcontainers.PostgreSql;

namespace PaymentsApi.Tests.Infrastructure;

/// <summary>
/// Database tests join this collection, so they run one at a time (pool-exhaustion tests hold most of the
/// server's connections). Unit tests never start a database.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Database";
}

/// <summary>
/// One PostgreSQL for the whole run. ConnectionStrings__Payments wins when set: Sentinel's sandbox provides a
/// database that way (it has no Docker), and so can a developer with a local server. Otherwise Testcontainers
/// starts postgres:16-alpine.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "ConnectionStrings__Payments";

    private PostgreSqlContainer? _container;

    public string ConnectionString { get; private set; } = "";

    /// <summary>The server's max_connections, so pool tests can stay under it.</summary>
    public int MaxServerConnections { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(external))
        {
            ConnectionString = external;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:16-alpine")
                .WithCommand("-c", "max_connections=250")
                .Build();
            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
        }

        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand("SHOW max_connections");
        MaxServerConnections = int.Parse((string)(await command.ExecuteScalarAsync())!, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>The connection string with extra settings, e.g. "Maximum Pool Size=10;Timeout=2".</summary>
    public string With(string settings) => $"{ConnectionString.TrimEnd(';')};{settings}";
}
