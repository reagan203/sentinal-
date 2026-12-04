using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Infrastructure.Remediations;

public static class RemediationRegistration
{
    /// <summary>Write side (PL-18): incident commands and human decisions. Used by the API and, for rollbacks, the worker.</summary>
    public static IServiceCollection AddSentinelWriteSide(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.AddSentinelJobQueue(configuration);
        services.TryAddSingleton<IncidentQueries>();
        services.TryAddSingleton<IncidentCommands>();
        services.TryAddSingleton<ApprovalCommands>();
        return services;
    }
}
