namespace Sentinel.Infrastructure.Sandbox;

/// <summary>Sentinel:Sandbox. Operator configuration for the real sandbox runner and patch workspace (PL-17).</summary>
/// <remarks>
/// Only the image NAME is configurable, and it must start with <see cref="ImagePrefix"/>. Every security-relevant
/// container flag is a constant in <see cref="DockerSandboxRunner"/> (deep-end S4).
/// </remarks>
public sealed class SandboxOptions
{
    public const string SectionName = "Sentinel:Sandbox";
    public const string ImagePrefix = "sentinel-sandbox-";

    /// <summary>
    /// Docker endpoint, e.g. unix:///var/run/docker.sock. Empty (the default) resolves it the way the docker CLI does:
    /// DOCKER_HOST, then the current docker context (Docker Desktop's pipe on Windows), then the default socket.
    /// </summary>
    public string? DockerEndpoint { get; set; }

    /// <summary>The sandbox image built by scripts/build-sandbox-image.ps1.</summary>
    public string Image { get; set; } = "sentinel-sandbox-payments:current";

    /// <summary>The throwaway database each run gets on its internal network (deep-end S3).</summary>
    public string DatabaseImage { get; set; } = "postgres:16-alpine";

    /// <summary>How long the throwaway database may take to become ready.</summary>
    public TimeSpan DatabaseReadyTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>The repository the workspace clones (HTTPS URL; a local path works for tests).</summary>
    public string? RepositoryUrl { get; set; }

    /// <summary>Where the bare mirror clone lives between runs.</summary>
    public string RepoCacheDir { get; set; } = Path.Combine(Path.GetTempPath(), "sentinel-repo-cache");

    /// <summary>Where per-run worktrees are created.</summary>
    public string WorktreeRoot { get; set; } = Path.Combine(Path.GetTempPath(), "sentinel-worktrees");

    /// <summary>The janitor removes sandbox containers, volumes and networks older than this.</summary>
    public TimeSpan JanitorMaxAge { get; set; } = TimeSpan.FromMinutes(10);
}
