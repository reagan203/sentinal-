using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>Lets `dotnet ef` run from the repo root. Reads SENTINEL_DB, defaulting to the .env.example dev database.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SentinelDbContext>
{
    public const string DevConnectionString =
        "Host=localhost;Port=5432;Database=sentinel;Username=sentinel;Password=sentinel-dev-password";

    public SentinelDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("SENTINEL_DB");
        var options = new DbContextOptionsBuilder<SentinelDbContext>()
            .UseNpgsql(string.IsNullOrWhiteSpace(cs) ? DevConnectionString : cs, PersistenceRegistration.ConfigureNpgsql)
            .Options;
        return new SentinelDbContext(options);
    }
}
