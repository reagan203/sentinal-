using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Sentinel.Infrastructure.Persistence;

public static class PersistenceRegistration
{
    /// <summary>Connection string: ConnectionStrings:Sentinel, else SENTINEL_DB, else the dev default.</summary>
    public static string ResolveConnectionString(IConfiguration configuration) =>
        configuration.GetConnectionString("Sentinel")
        ?? configuration["SENTINEL_DB"]
        ?? DesignTimeDbContextFactory.DevConnectionString;

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        npgsql.MigrationsAssembly(typeof(SentinelDbContext).Assembly.FullName);
        npgsql.MigrationsHistoryTable("__EFMigrationsHistory");
    }

    /// <summary>Pooled DbContext factory plus a scoped context, with transient-failure retry.</summary>
    public static IServiceCollection AddSentinelPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        _ = configuration;
        if (services.Any(d => d.ServiceType == typeof(IDbContextFactory<SentinelDbContext>)))
        {
            return services;
        }

        // Resolved lazily from the final IConfiguration so test hosts can override the connection string.
        services.AddPooledDbContextFactory<SentinelDbContext>((sp, o) => o.UseNpgsql(
            ResolveConnectionString(sp.GetRequiredService<IConfiguration>()), npgsql =>
        {
            ConfigureNpgsql(npgsql);
            npgsql.EnableRetryOnFailure(3);
            npgsql.CommandTimeout(30); // PL-19 budget; long advisory-lock waits set their own timeout
        }));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<SentinelDbContext>>().CreateDbContext());
        return services;
    }
}
