using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Jobs;

public static class JobQueueRegistration
{
    /// <summary>JobQueue and IJobScheduler (API and worker both enqueue; only the worker claims).</summary>
    public static IServiceCollection AddSentinelJobQueue(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.AddOptions<JobOptions>()
            .Bind(configuration.GetSection(JobOptions.SectionName))
            .Validate(o => o.Slots >= 1, "Sentinel:Jobs:Slots must be at least 1.")
            .Validate(o => o.MaxAttempts >= 1, "Sentinel:Jobs:MaxAttempts must be at least 1.")
            .Validate(o => o.HeartbeatInterval < o.LeaseDuration, "Sentinel:Jobs:HeartbeatInterval must be shorter than LeaseDuration.")
            .ValidateOnStart();
        services.TryAddSingleton<JobQueue>();
        services.TryAddSingleton<IJobScheduler, PostgresJobScheduler>();
        return services;
    }
}
