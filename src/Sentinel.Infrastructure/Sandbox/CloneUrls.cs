using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sentinel.Infrastructure.GitHub;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Sandbox;

/// <summary>Where <see cref="GitPatchWorkspace"/> clones a repository from.</summary>
public interface ICloneUrlSource
{
    /// <summary>The clone URL, or an <see cref="InvalidOperationException"/> that says what to set.</summary>
    Task<string> ResolveAsync(string repoId, CancellationToken ct);
}

/// <summary>
/// The clone URL of a connected repository (PL-24). Sentinel:Sandbox:RepositoryUrl stands for the configured repository
/// only; a service in any other connected repository is cloned from its own, never from that one.
/// </summary>
public sealed class RepositoryCloneUrls(
    IDbContextFactory<SentinelDbContext> contexts,
    IOptions<SandboxOptions> sandbox,
    IOptions<GitHubOptions> github) : ICloneUrlSource
{
    public async Task<string> ResolveAsync(string repoId, CancellationToken ct)
    {
        string? fullName = null;
        if (Guid.TryParse(repoId, out var id))
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.Repositories.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Owner, r.Name }).FirstOrDefaultAsync(ct);
            fullName = row is { Owner.Length: > 0, Name.Length: > 0 } ? $"{row.Owner}/{row.Name}" : null;
        }

        return Choose(fullName, sandbox.Value, github.Value.Repository);
    }

    internal static string Choose(string? fullName, SandboxOptions options, string configuredRepository)
    {
        var isConfigured = fullName is null || configuredRepository.Length == 0
            || string.Equals(fullName, configuredRepository.Trim(), StringComparison.OrdinalIgnoreCase);
        if (isConfigured && !string.IsNullOrWhiteSpace(options.RepositoryUrl))
        {
            return options.RepositoryUrl;
        }

        var name = fullName ?? (configuredRepository.Length > 0 ? configuredRepository.Trim() : null);
        return name is null
            ? throw new InvalidOperationException("No repository to clone: connect one to the project, or set Sentinel:Sandbox:RepositoryUrl.")
            : $"{options.CloneBaseUrl.TrimEnd('/')}/{name}.git";
    }
}
