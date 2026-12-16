using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.Infrastructure.GitHub;

public static class GitHubRegistration
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// GitHub identity: options from SENTINEL_GITHUB_*, the token provider, and the REST client. The token provider is
    /// also the git workspace's token source; without credentials it answers null, which is anonymous access.
    /// </summary>
    public static IServiceCollection AddSentinelGitHubAccess(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GitHubOptions>().Configure(o => GitHubOptions.Configure(o, configuration));
        services.AddHttpClient(GitHubApiClient.HttpClientName, c => c.Timeout = RequestTimeout);
        services.AddHttpClient(GitHubTokenProvider.HttpClientName, c => c.Timeout = RequestTimeout);
        services.TryAddSingleton<GitHubTokenProvider>();
        services.TryAddSingleton<IGitAccessTokenSource>(sp => sp.GetRequiredService<GitHubTokenProvider>());
        services.TryAddSingleton<GitHubApiClient>();
        return services;
    }

    /// <summary>The real IRepositoryReader (PL-11): GitHub contents and commits API with the App's installation token.</summary>
    public static IServiceCollection AddSentinelRepositoryReader(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSentinelGitHubAccess(configuration);
        services.EnsurePersistence(configuration);
        services.AddOptions<GitHubOptions>()
            .Validate(o => o.HasCredentials,
                "Set SENTINEL_GITHUB_APP_ID, SENTINEL_GITHUB_INSTALLATION_ID and SENTINEL_GITHUB_PRIVATE_KEY_PATH (or SENTINEL_GITHUB_TOKEN) when Sentinel:Adapters:Repository = Real.")
            .ValidateOnStart();
        services.TryAddSingleton<GitHubRepositoryReader>();
        services.TryAddSingleton<IRepositoryReader>(sp => sp.GetRequiredService<GitHubRepositoryReader>());
        services.TryAddSingleton<IRepositoryAccessCheck>(sp => sp.GetRequiredService<GitHubRepositoryReader>());
        return services;
    }

    /// <summary>The real IPipelineGateway (PL-14). Needs an IPatchWorkspace and the database (IdempotencyKeys).</summary>
    public static IServiceCollection AddSentinelPipelineGateway(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSentinelGitHubAccess(configuration);
        services.EnsurePersistence(configuration);
        services.AddOptions<GitHubOptions>()
            .Validate(o => o.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                "SENTINEL_GITHUB_REPOSITORY (owner/name) is required when Sentinel:Adapters:Pipeline = Real.")
            .Validate(o => o.HasCredentials,
                "Set SENTINEL_GITHUB_APP_ID, SENTINEL_GITHUB_INSTALLATION_ID and SENTINEL_GITHUB_PRIVATE_KEY_PATH (or SENTINEL_GITHUB_TOKEN) when Sentinel:Adapters:Pipeline = Real.")
            .ValidateOnStart();
        services.TryAddSingleton<IdempotencyStore>();
        services.TryAddSingleton<GitHubPipelineGateway>();
        services.TryAddSingleton<IPipelineGateway>(sp => sp.GetRequiredService<GitHubPipelineGateway>());
        return services;
    }
}
