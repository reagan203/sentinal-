using Sentinel.Domain;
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

/// <summary>
/// The part of a repository that belongs to one service, and how to test it (PL-24). Built in C# from the service's
/// stored settings; the LLM never sees or sets it. No project means no path is writable.
/// </summary>
/// <param name="Path">Folder with the service's code, e.g. "demo/PaymentsApi"; "." is the repository root.</param>
/// <param name="PatchFolders">Folders below it that a patch may change, e.g. "src" and "tests".</param>
/// <param name="SandboxImage">Local image that builds and tests it, named sentinel-sandbox-*.</param>
/// <param name="DatabaseConnectionName">ConnectionStrings name of the throwaway test database; null for none.</param>
public sealed partial record CodeProject(string Path, IReadOnlyList<string> PatchFolders, string? SandboxImage = null, string? DatabaseConnectionName = null)
{
    /// <summary>The repository root as a <see cref="Path"/>.</summary>
    public const string Root = ".";

    /// <summary>Repository-relative prefixes a patch may touch, each ending in "/".</summary>
    public IReadOnlyList<string> AllowedRoots =>
        [.. PatchFolders.Where(IsFolder).Select(f => Path == Root ? $"{f}/" : $"{Path}/{f}/")];

    /// <summary>True for a plain relative folder: forward slashes, no "..", no hidden segment, no spaces.</summary>
    /// <param name="folder">Folder to check.</param>
    public static bool IsFolder(string? folder) => folder is not null && folder.Length <= FieldLimits.Folder && FolderPattern().IsMatch(folder);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_.-]*(/[A-Za-z0-9_][A-Za-z0-9_.-]*)*\\z")]
    private static partial System.Text.RegularExpressions.Regex FolderPattern();
}

/// <summary>Creates a working copy of a repository at a sha with a diff applied. Real and fake both use local git (PL-17).</summary>
public interface IPatchWorkspace
{
    /// <summary>Creates a workspace with <paramref name="unifiedDiff"/> applied on top of <paramref name="baseSha"/>.</summary>
    /// <param name="repoId">Repositories.Id as a string.</param>
    /// <param name="baseSha">Commit to start from.</param>
    /// <param name="unifiedDiff">Patch to apply (git apply). A diff that does not apply throws <see cref="InvalidOperationException"/>.</param>
    /// <param name="allowedRoots">Path prefixes the patch may touch (<see cref="CodeProject.AllowedRoots"/>). Empty allows nothing.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<WorkspaceHandle> CreateAsync(string repoId, string baseSha, string unifiedDiff, IReadOnlyList<string> allowedRoots, CancellationToken ct);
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
