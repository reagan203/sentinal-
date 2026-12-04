using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sentinel.Infrastructure.Deployments;

public static class DeploymentRegistration
{
    /// <summary>API side of PL-16: record deployments and serve gate verdicts. The verifier comes from AddSentinelAdapters (Fake) or Dev 2 (Real).</summary>
    public static IServiceCollection AddSentinelDeployments(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.TryAddSingleton<DeploymentService>();
        return services;
    }
}
