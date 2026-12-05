using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.GitHub;

/// <summary>FR-02: can Sentinel read this repository? Null when yes, otherwise a reason for a 400.</summary>
public interface IRepositoryAccessCheck
{
    Task<string?> CheckAccessAsync(string owner, string name, CancellationToken ct);
}

/// <summary>Repository = Fake: nothing to check.</summary>
public sealed class NoRepositoryAccessCheck : IRepositoryAccessCheck
{
    public Task<string?> CheckAccessAsync(string owner, string name, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>
/// The real IRepositoryReader (PL-11, FR-09) over the GitHub REST API with the App's installation token. The repoId
/// is a Repositories.Id; its row names owner, name and default branch. Anything else (or a row without owner/name)
/// falls back to SENTINEL_GITHUB_REPOSITORY and Sentinel:GitHub:BaseBranch: the demo has one repository (SRS 1.2), and
/// PaymentsApi lives in it under demo/PaymentsApi.
/// </summary>
public sealed class GitHubRepositoryReader(GitHubApiClient api, IDbContextFactory<SentinelDbContext> contexts, IOptions<GitHubOptions> options) : IRepositoryReader, IRepositoryAccessCheck
{
    /// <summary>Most commits one call returns (each costs a detail request).</summary>
    public const int MaxCommits = 30;

    /// <summary>Parallel commit-detail requests (keeps us well inside GitHub's secondary rate limits).</summary>
    public const int DetailParallelism = 4;

    public async Task<RepoFile?> GetFileAsync(string repoId, string path, string? gitRef, CancellationToken ct)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized.Split('/').Any(p => p is ".." or "."))
        {
            return null;
        }

        var repo = await ResolveAsync(repoId, ct);
        var @ref = string.IsNullOrWhiteSpace(gitRef) ? repo.DefaultBranch : gitRef;
        var json = await api.TryGetAsync($"repos/{repo.Owner}/{repo.Name}/contents/{EscapePath(normalized)}?ref={Uri.EscapeDataString(@ref)}", ct);
        if (json is not { ValueKind: JsonValueKind.Object } file || Str(file, "type") != "file")
        {
            return null; // 404, or a directory listing (array) or a symlink/submodule
        }

        var sha = Str(file, "sha")!;
        var encoding = Str(file, "encoding");
        var content = Str(file, "content");
        if (encoding != "base64" || string.IsNullOrEmpty(content))
        {
            // Files over 1 MB come back with encoding "none" and no content: read the blob instead.
            var blob = await api.GetAsync($"repos/{repo.Owner}/{repo.Name}/git/blobs/{sha}", ct);
            content = Str(blob, "content") ?? string.Empty;
        }

        return new RepoFile(normalized, DecodeBase64(content), sha);
    }

    public async Task<IReadOnlyList<CommitInfo>> GetRecentCommitsAsync(string repoId, int count, CancellationToken ct)
    {
        count = Math.Clamp(count, 0, MaxCommits);
        if (count == 0)
        {
            return [];
        }

        var repo = await ResolveAsync(repoId, ct);
        var list = await api.GetAsync($"repos/{repo.Owner}/{repo.Name}/commits?sha={Uri.EscapeDataString(repo.DefaultBranch)}&per_page={count}", ct);
        var shas = list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(c => Str(c, "sha")).OfType<string>().Take(count).ToList()
            : [];

        var details = new CommitInfo[shas.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, shas.Count), new ParallelOptions { MaxDegreeOfParallelism = DetailParallelism, CancellationToken = ct },
            async (i, token) => details[i] = ToCommit(await api.GetAsync($"repos/{repo.Owner}/{repo.Name}/commits/{shas[i]}", token)));
        return details.OrderByDescending(c => c.CommittedAt).ToList();
    }

    public async Task<string> GetCommitDiffAsync(string repoId, string sha, CancellationToken ct)
    {
        if (sha.Length is < 4 or > 64 || !sha.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("A commit sha is 4 to 64 hex characters.", nameof(sha));
        }

        var repo = await ResolveAsync(repoId, ct);
        return await api.GetTextAsync($"repos/{repo.Owner}/{repo.Name}/commits/{sha}", "application/vnd.github.diff", ct);
    }

    /// <summary>
    /// FR-02: the installation can read owner/name. Null when it can, otherwise a short reason for a 400. Used by
    /// POST /projects/{id}/repositories when Repository = Real.
    /// </summary>
    public async Task<string?> CheckAccessAsync(string owner, string name, CancellationToken ct)
    {
        try
        {
            var repo = await api.TryGetAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}", ct);
            return repo is null
                ? $"The GitHub App installation cannot see {owner}/{name}. Install the App on that repository."
                : null;
        }
        catch (GitHubApiException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return $"GitHub refused access to {owner}/{name} ({(int)ex.Status}). Check the App's permissions and installation.";
        }
    }

    private async Task<(string Owner, string Name, string DefaultBranch)> ResolveAsync(string repoId, CancellationToken ct)
    {
        if (Guid.TryParse(repoId, out var id))
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.Repositories.AsNoTracking().Where(r => r.Id == id)
                .Select(r => new { r.Owner, r.Name, r.DefaultBranch }).FirstOrDefaultAsync(ct);
            if (row is not null && row.Owner.Length > 0 && row.Name.Length > 0)
            {
                return (row.Owner, row.Name, string.IsNullOrWhiteSpace(row.DefaultBranch) ? options.Value.BaseBranch : row.DefaultBranch);
            }
        }

        var parts = options.Value.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2
            ? (parts[0], parts[1], options.Value.BaseBranch)
            : throw new InvalidOperationException($"Repository '{repoId}' is not in Repositories and SENTINEL_GITHUB_REPOSITORY (owner/name) is not set.");
    }

    private static CommitInfo ToCommit(JsonElement c)
    {
        var commit = c.GetProperty("commit");
        var author = commit.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        var committer = commit.TryGetProperty("committer", out var m) && m.ValueKind == JsonValueKind.Object ? m : author;
        var when = Str(committer, "date") is { } d && DateTimeOffset.TryParse(d, out var at) ? at
            : Str(author, "date") is { } d2 && DateTimeOffset.TryParse(d2, out var at2) ? at2 : DateTimeOffset.MinValue;
        var files = c.TryGetProperty("files", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().Select(x => Str(x, "filename")).OfType<string>().ToList()
            : [];
        return new CommitInfo(Str(c, "sha")!, Str(commit, "message") ?? string.Empty, Str(author, "name") ?? string.Empty, when, files);
    }

    private static string DecodeBase64(string content) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(content.Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal)));

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
