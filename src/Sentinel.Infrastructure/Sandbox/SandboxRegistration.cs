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
        services.AddOptions<SandboxOptions>()
            .Validate(o => !string.IsNullOrWhiteSpace(o.RepositoryUrl), "Sentinel:Sandbox:RepositoryUrl is required when Sentinel:Adapters:Workspace = Real.")
            .ValidateOnStart();
        services.TryAddSingleton<IGitAccessTokenSource, AnonymousGitAccess>();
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
            .Validate(o => o.Image.StartsWith(SandboxOptions.ImagePrefix, StringComparison.Ordinal) && !o.Image.Contains('/'),
                $"Sentinel:Sandbox:Image must be a local image named {SandboxOptions.ImagePrefix}*.")
            .Validate(o => string.IsNullOrWhiteSpace(o.DockerEndpoint)
                    || (Uri.TryCreate(o.DockerEndpoint, UriKind.Absolute, out var u) && u.Scheme is "unix" or "npipe" or "tcp"),
                "Sentinel:Sandbox:DockerEndpoint must be a unix://, npipe:// or tcp:// URI.")
            .ValidateOnStart();
    }

    private sealed class SandboxOptionsMarker;
}
