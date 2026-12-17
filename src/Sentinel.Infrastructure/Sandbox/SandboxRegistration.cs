using Docker.DotNet;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.Infrastructure.Sandbox;

public static class SandboxRegistration
{
    /// <summary>The real IPatchWorkspace: bare mirror + git worktree + git apply (PL-17).</summary>
    public static IServiceCollection AddSentinelPatchWorkspace(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSandboxOptions(configuration);
        services.EnsurePersistence(configuration);
        services.AddOptions<GitHub.GitHubOptions>().Configure(o => GitHub.GitHubOptions.Configure(o, configuration));
        services.TryAddSingleton<IGitAccessTokenSource, AnonymousGitAccess>();
        services.TryAddSingleton<ICloneUrlSource, RepositoryCloneUrls>();
        services.TryAddSingleton<GitPatchWorkspace>();
        services.TryAddSingleton<IPatchWorkspace>(sp => sp.GetRequiredService<GitPatchWorkspace>());
        return services;
    }

    /// <summary>The real ISandboxRunner: locked-down Docker containers (PL-17). Needs an IPatchWorkspace.</summary>
    public static IServiceCollection AddSentinelSandboxRunner(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSandboxOptions(configuration);
        services.TryAddSingleton<ISecretRedactor, SecretRedactor>();
        services.TryAddSingleton<IDockerClient>(sp => CreateDockerClient(sp.GetRequiredService<IOptions<SandboxOptions>>().Value));
        services.TryAddSingleton<SandboxJanitor>();
        services.TryAddSingleton<DockerSandboxRunner>();
        services.TryAddSingleton<ISandboxRunner>(sp => sp.GetRequiredService<DockerSandboxRunner>());
        return services;
    }

    /// <summary>Only a Docker client for the health check, while the sandbox itself is simulated (PL-25).</summary>
    public static IServiceCollection AddSandboxDockerProbe(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSandboxOptions(configuration);
        services.TryAddSingleton<IDockerClient>(sp => CreateDockerClient(sp.GetRequiredService<IOptions<SandboxOptions>>().Value));
        return services;
    }

    /// <summary>The configured endpoint, or the docker CLI's own resolution (DOCKER_HOST, current context).</summary>
    public static IDockerClient CreateDockerClient(SandboxOptions options) =>
        string.IsNullOrWhiteSpace(options.DockerEndpoint)
            ? new DockerClientBuilder().Build()
            : new DockerClientBuilder().WithEndpoint(new Uri(options.DockerEndpoint)).Build();

    private static void AddSandboxOptions(this IServiceCollection services, IConfiguration configuration)
    {
        if (services.Any(d => d.ServiceType == typeof(SandboxOptionsMarker)))
        {
            return;
        }

        services.AddSingleton<SandboxOptionsMarker>();
        services.AddOptions<SandboxOptions>()
            .Bind(configuration.GetSection(SandboxOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.CloneBaseUrl, UriKind.Absolute, out var clone) && clone.Scheme == "https" && clone.UserInfo.Length == 0,
                "Sentinel:Sandbox:CloneBaseUrl must be an https URL without credentials.")
            .Validate(o => string.IsNullOrWhiteSpace(o.DockerEndpoint)
                    || (Uri.TryCreate(o.DockerEndpoint, UriKind.Absolute, out var u) && u.Scheme is "unix" or "npipe" or "tcp"),
                "Sentinel:Sandbox:DockerEndpoint must be a unix://, npipe:// or tcp:// URI.")
            .Validate(o => o.LimitsAreAllowed,
                FormattableString.Invariant($"Sentinel:Sandbox limits can be lowered, never raised: MemoryMb {SandboxOptions.MinMemoryMb} to {SandboxOptions.MaxMemoryMb}, ")
                + FormattableString.Invariant($"Cpus {SandboxOptions.MinCpus} to {SandboxOptions.MaxCpus}, RunTimeout {SandboxOptions.MinRunTimeout} to {SandboxOptions.MaxRunTimeout}."))
            .ValidateOnStart();
    }

    private sealed class SandboxOptionsMarker;
}
