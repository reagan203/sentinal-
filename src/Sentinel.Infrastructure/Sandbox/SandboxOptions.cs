using Sentinel.Domain;
namespace Sentinel.Infrastructure.Sandbox;

/// <summary>Sentinel:Sandbox. Operator configuration for the real sandbox runner and patch workspace (PL-17).</summary>
/// <remarks>
/// The image is not here: each service names its own (Services.Delivery_SandboxImage), and it must be a local image that
/// <see cref="IsSandboxImage"/> accepts. Every security-relevant container flag is a constant in
/// <see cref="DockerSandboxRunner"/> (deep-end S4). The three limits below can be set lower than the design rule's
/// 1 GB / 2 CPU / 180 s on a small machine, never higher: a higher value stops the worker at start.
/// </remarks>
public sealed partial class SandboxOptions
{
    public const string SectionName = "Sentinel:Sandbox";
    public const string ImagePrefix = "sentinel-sandbox-";

    /// <summary>One line of git or test output, as far as it is reported.</summary>
    internal const int MaxMessageLength = 300;

    /// <summary>
    /// True for a local image built by scripts/build-sandbox-image: "sentinel-sandbox-{name}[:tag]". No registry and no
    /// path, so a service can never be pointed at an image from elsewhere (S4).
    /// </summary>
    public static bool IsSandboxImage(string? image) => image is not null && image.Length <= FieldLimits.SandboxImage && ImagePattern().IsMatch(image);

    [System.Text.RegularExpressions.GeneratedRegex(@"^sentinel-sandbox-[a-z0-9][a-z0-9._-]*(:[A-Za-z0-9_][A-Za-z0-9_.-]{0,127})?\z")]
    private static partial System.Text.RegularExpressions.Regex ImagePattern();

    /// <summary>The design rule's limits: the defaults, and the most an operator can set.</summary>
    public const int MaxMemoryMb = 1024;
    public const double MaxCpus = 2;
    public static readonly TimeSpan MaxRunTimeout = TimeSpan.FromSeconds(180);

    /// <summary>Below these a .NET build cannot finish, so every fix would come back as Inconclusive.</summary>
    public const int MinMemoryMb = 256;
    public const double MinCpus = 0.5;
    public static readonly TimeSpan MinRunTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Memory of one run, without swap.</summary>
    public int MemoryMb { get; set; } = MaxMemoryMb;

    public double Cpus { get; set; } = MaxCpus;

    /// <summary>The longest a run may take; a request can ask for less.</summary>
    public TimeSpan RunTimeout { get; set; } = MaxRunTimeout;

    internal bool LimitsAreAllowed =>
        MemoryMb is >= MinMemoryMb and <= MaxMemoryMb
        && Cpus is >= MinCpus and <= MaxCpus
        && RunTimeout >= MinRunTimeout && RunTimeout <= MaxRunTimeout;

    /// <summary>
    /// Docker endpoint, e.g. unix:///var/run/docker.sock. Empty (the default) resolves it the way the docker CLI does:
    /// DOCKER_HOST, then the current docker context (Docker Desktop's pipe on Windows), then the default socket.
    /// </summary>
    public string? DockerEndpoint { get; set; }

    /// <summary>The throwaway database each run gets on its internal network (deep-end S3).</summary>
    public string DatabaseImage { get; set; } = "postgres:16-alpine";

    /// <summary>How long the throwaway database may take to become ready.</summary>
    public TimeSpan DatabaseReadyTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Clone URL of the configured repository (SENTINEL_GITHUB_REPOSITORY); a local path works for tests. Other
    /// connected repositories are cloned from <see cref="CloneBaseUrl"/>.
    /// </summary>
    public string? RepositoryUrl { get; set; }

    /// <summary>Where connected repositories are cloned from: {CloneBaseUrl}/{owner}/{name}.git.</summary>
    public string CloneBaseUrl { get; set; } = "https://github.com";

    /// <summary>Where the bare mirror clone lives between runs.</summary>
    public string RepoCacheDir { get; set; } = Path.Combine(Path.GetTempPath(), "sentinel-repo-cache");

    /// <summary>Where per-run worktrees are created.</summary>
    public string WorktreeRoot { get; set; } = Path.Combine(Path.GetTempPath(), "sentinel-worktrees");

    /// <summary>The janitor removes sandbox containers, volumes and networks older than this.</summary>
    public TimeSpan JanitorMaxAge { get; set; } = TimeSpan.FromMinutes(10);
}
