using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sentinel.Infrastructure.Persistence.Queries;

public static class ReadModelRegistration
{
    /// <summary>Query classes for the read API (PL-05). They always read Postgres.</summary>
    public static IServiceCollection AddSentinelReadModels(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.TryAddSingleton<CatalogQueries>();
        services.TryAddSingleton<IncidentQueries>();
        services.TryAddSingleton<ServiceTelemetryQueries>();
        services.TryAddSingleton<Auth.UserAccounts>();
        return services;
    }
}
