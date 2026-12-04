using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>IRepositoryReader over fixtures/inc-1042/repo (files at v1.4.2 plus commits.json). The repoId is ignored.</summary>
public sealed class SnapshotRepositoryReader : IRepositoryReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _filesDir;
    private readonly List<CommitRow> _commits;

    public SnapshotRepositoryReader(IOptions<FixtureOptions> options) : this(FixturePaths.Incident(options.Value)) { }

    public SnapshotRepositoryReader(string incidentFixtureDir)
    {
        var repo = Path.Combine(incidentFixtureDir, "repo");
        _filesDir = Path.Combine(repo, "files");
        _commits = JsonSerializer.Deserialize<List<CommitRow>>(File.ReadAllText(Path.Combine(repo, "commits.json")), Json)!
            .OrderByDescending(c => c.CommittedAt)
            .ToList();
    }

    /// <summary>Directory holding the snapshot's files (used by TempDirWorkspace).</summary>
    public string FilesDirectory => _filesDir;

    public async Task<RepoFile?> GetFileAsync(string repoId, string path, string? gitRef, CancellationToken ct)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var full = Path.Combine(_filesDir, normalized);
        if (!File.Exists(full))
        {
            return null;
        }

        var content = await File.ReadAllTextAsync(full, ct);
        return new RepoFile(normalized, content, GitBlobSha(content));
    }

    public Task<IReadOnlyList<CommitInfo>> GetRecentCommitsAsync(string repoId, int count, CancellationToken ct)
    {
        IReadOnlyList<CommitInfo> result = _commits
            .Take(Math.Max(0, count))
            .Select(c => new CommitInfo(c.Sha, c.Message, c.Author, c.CommittedAt, c.ChangedFiles))
            .ToList();
        return Task.FromResult(result);
    }

    public Task<string> GetCommitDiffAsync(string repoId, string sha, CancellationToken ct)
    {
        var commit = _commits.FirstOrDefault(c => c.Sha.StartsWith(sha, StringComparison.OrdinalIgnoreCase))
            ?? throw new NotFoundException("Commit", sha);
        return Task.FromResult(commit.Diff);
    }

    /// <summary>Git blob sha1: sha1("blob {byteLength}\0{content}").</summary>
    public static string GitBlobSha(string content)
    {
        var body = Encoding.UTF8.GetBytes(content);
        var header = Encoding.ASCII.GetBytes($"blob {body.Length}\0");
        return Convert.ToHexStringLower(SHA1.HashData([.. header, .. body]));
    }

    private sealed record CommitRow(string Sha, string Message, string Author, DateTimeOffset CommittedAt, List<string> ChangedFiles, string Diff);
}
