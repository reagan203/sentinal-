namespace Sentinel.Contracts;

/// <summary>Reads source code and history. Real: GitHub App + Octokit (PL-11). Fake: SnapshotRepositoryReader.</summary>
/// <remarks>CT-04: a file comes back with its blob sha; a missing path returns null. CT-05: commits newest first with changed files.</remarks>
public interface IRepositoryReader
{
    /// <summary>Returns a file at a ref, or null when the path does not exist (CT-04).</summary>
    /// <param name="repoId">Repositories.Id as a string.</param>
    /// <param name="path">Repository-relative path with forward slashes.</param>
    /// <param name="gitRef">Branch, tag or sha; null means the default branch.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<RepoFile?> GetFileAsync(string repoId, string path, string? gitRef, CancellationToken ct);

    /// <summary>Returns recent commits on the default branch, newest first, each with changed file paths (CT-05).</summary>
    /// <param name="repoId">Repositories.Id as a string.</param>
    /// <param name="count">Maximum commits (real adapter caps at 30).</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<CommitInfo>> GetRecentCommitsAsync(string repoId, int count, CancellationToken ct);

    /// <summary>Returns the unified diff of a commit.</summary>
    /// <param name="repoId">Repositories.Id as a string.</param>
    /// <param name="sha">Full or short commit sha.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<string> GetCommitDiffAsync(string repoId, string sha, CancellationToken ct);
}

/// <summary>A file's content at a ref.</summary>
/// <param name="Path">Repository-relative path.</param>
/// <param name="Content">UTF-8 text content.</param>
/// <param name="BlobSha">Git blob sha of the content.</param>
public sealed record RepoFile(string Path, string Content, string BlobSha);

/// <summary>A commit summary.</summary>
/// <param name="Sha">Commit sha.</param>
/// <param name="Message">Commit message.</param>
/// <param name="Author">Author name.</param>
/// <param name="CommittedAt">Commit time.</param>
/// <param name="ChangedFiles">Paths changed by the commit.</param>
public sealed record CommitInfo(string Sha, string Message, string Author, DateTimeOffset CommittedAt, IReadOnlyList<string> ChangedFiles);

/// <summary>Creates a working copy of a repository at a sha with a diff applied. Real and fake both use local git (PL-17).</summary>
public interface IPatchWorkspace
{
    /// <summary>Creates a workspace with <paramref name="unifiedDiff"/> applied on top of <paramref name="baseSha"/>.</summary>
    /// <param name="repoId">Repositories.Id as a string.</param>
    /// <param name="baseSha">Commit to start from.</param>
    /// <param name="unifiedDiff">Patch to apply (git apply). A diff that does not apply throws <see cref="InvalidOperationException"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<WorkspaceHandle> CreateAsync(string repoId, string baseSha, string unifiedDiff, CancellationToken ct);
}

/// <summary>A temporary working copy. Disposing it deletes the directory.</summary>
public sealed class WorkspaceHandle : IAsyncDisposable
{
    private readonly Func<ValueTask>? _cleanup;
    private int _disposed;

    /// <summary>Creates a handle.</summary>
    /// <param name="path">Absolute directory of the working copy.</param>
    /// <param name="cleanup">Deletes the working copy; called once on dispose.</param>
    public WorkspaceHandle(string path, Func<ValueTask>? cleanup = null)
    {
        Path = path;
        _cleanup = cleanup;
    }

    /// <summary>Absolute directory of the working copy.</summary>
    public string Path { get; }

    /// <summary>Deletes the working copy. Safe to call twice.</summary>
    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 && _cleanup is not null ? _cleanup() : ValueTask.CompletedTask;
}
