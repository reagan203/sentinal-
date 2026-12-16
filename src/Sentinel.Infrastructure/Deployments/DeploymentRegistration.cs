using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sentinel.Infrastructure.Deployments;

public static class DeploymentRegistration
{
    /// <summary>
    /// Records deployments and serves gate verdicts (PL-16). Verifier = Real measures the service here too, so cd.yml's gate
    /// gets an answer for a release no incident is about; Fake comes from AddSentinelAdapters.
    /// </summary>
    public static IServiceCollection AddSentinelDeployments(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.TryAddSingleton<DeploymentService>();
        var adapters = configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new SentinelAdapterOptions();
        if (adapters.Verifier == AdapterMode.Real)
        {
            services.AddOptions<OrchestrationOptions>().Bind(configuration.GetSection(OrchestrationOptions.SectionName));
            services.TryAddSingleton<IDeploymentCatalog, EfDeploymentCatalog>();
            services.TryAddSingleton<IDeploymentVerifier, DeploymentVerifier>();
        }

        return services;
    }
}
