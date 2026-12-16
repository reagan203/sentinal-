using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sentinel.Infrastructure.Pipeline;

public static class PipelineRegistration
{
    /// <summary>API side of PL-15: store verified deliveries and enqueue their processing.</summary>
    public static IServiceCollection AddSentinelWebhookIntake(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.TryAddSingleton<WebhookIntake>();
        return services;
    }

    /// <summary>Worker side of PL-15: the processor shared by webhook.process and pipeline.poll. Needs an IOrchestrator.</summary>
    public static IServiceCollection AddSentinelPipelineProcessing(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.AddOptions<PipelineOptions>()
            .Bind(configuration.GetSection(PipelineOptions.SectionName))
            .Validate(o => o.PollInterval >= TimeSpan.FromSeconds(1), "Sentinel:Pipeline:PollInterval must be at least 1 s.")
            .Validate(o => o.PollGiveUpAfter > o.PollInterval, "Sentinel:Pipeline:PollGiveUpAfter must be longer than PollInterval.")
            .Validate(o => o.PollBatchSize >= 1, "Sentinel:Pipeline:PollBatchSize must be at least 1.")
            .ValidateOnStart();
        services.TryAddScoped<PipelineEventProcessor>();
        return services;
    }
}
