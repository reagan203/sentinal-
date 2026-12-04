using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Sentinel.IntegrationTests.Persistence;

/// <summary>
/// One postgres:16-alpine container per test collection. Each test class asks for its own database, so classes
/// never see each other's rows.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("sentinel")
        .WithUsername("sentinel")
        .WithPassword("sentinel-test")
        // Every test gets its own database and connection pool; the default 100 connections run out on a full run.
        .WithCommand("-c", "max_connections=500")
        .Build();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync(string? name = null)
    {
        name ??= "t_" + Guid.NewGuid().ToString("N");
        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
        await cmd.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = name,
            // Idle pooled connections of finished tests are closed quickly instead of after 5 minutes.
            ConnectionIdleLifetime = 5,
            ConnectionPruningInterval = 1,
        }.ConnectionString;
    }

    /// <summary>Creates a database and applies every migration to it.</summary>
    public async Task<string> CreateMigratedDatabaseAsync()
    {
        var cs = await CreateDatabaseAsync();
        await using var db = CreateContext(cs);
        await db.Database.MigrateAsync();
        return cs;
    }

    public static SentinelDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<SentinelDbContext>()
            .UseNpgsql(connectionString, PersistenceRegistration.ConfigureNpgsql)
            .Options);

    public static IDbContextFactory<SentinelDbContext> CreateFactory(string connectionString) => new Factory(connectionString);

    private sealed class Factory(string connectionString) : IDbContextFactory<SentinelDbContext>
    {
        public SentinelDbContext CreateDbContext() => CreateContext(connectionString);
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
