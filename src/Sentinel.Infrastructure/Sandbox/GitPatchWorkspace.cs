using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Sandbox;

/// <summary>Supplies a token for HTTPS git access. PL-11 provides the GitHub App installation token.</summary>
public interface IGitAccessTokenSource
{
    /// <summary>Returns a token, or null for anonymous access (a public repository or a local path).</summary>
    Task<string?> GetTokenAsync(CancellationToken ct);
}

/// <summary>Anonymous git access: used until the GitHub App exists (PL-11).</summary>
public sealed class AnonymousGitAccess : IGitAccessTokenSource
{
    public Task<string?> GetTokenAsync(CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>
/// Real <see cref="IPatchWorkspace"/> (PL-17). Keeps a bare mirror of the repository under
/// Sentinel:Sandbox:RepoCacheDir, fetches before each run, adds a detached git worktree at the base sha in a temp
/// directory and applies the diff with git apply. Diffs outside <see cref="DiffPolicy"/> are rejected with
/// <see cref="PatchRejectedException"/> (an <see cref="InvalidOperationException"/>, as the contract requires).
/// </summary>
public sealed partial class GitPatchWorkspace(
    IOptions<SandboxOptions> options,
    IGitAccessTokenSource tokens,
    ILogger<GitPatchWorkspace> logger) : IPatchWorkspace
{
    private static readonly TimeSpan GitTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim _mirrorLock = new(1, 1);

    public async Task<WorkspaceHandle> CreateAsync(string repoId, string baseSha, string unifiedDiff, CancellationToken ct)
    {
        if (!ShaPattern().IsMatch(baseSha))
        {
            throw new PatchRejectedException($"base sha '{baseSha}' is not a hex commit id");
        }

        var rejection = DiffPolicy.Check(unifiedDiff);
        if (rejection is not null)
        {
            logger.LogWarning("Patch for repository {RepoId} at {BaseSha} rejected: {Reason}", repoId, baseSha, rejection);
            throw new PatchRejectedException(rejection);
        }

        var url = options.Value.RepositoryUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("Sentinel:Sandbox:RepositoryUrl is not set.");
        }

        var env = await GitEnvironmentAsync(url, ct);
        var mirror = await UpdateMirrorAsync(url, env, ct);

        var exists = await RunGitAsync(null, env, ct, "--git-dir", mirror, "cat-file", "-e", baseSha + "^{commit}");
        if (exists.ExitCode != 0)
        {
            throw new PatchRejectedException($"commit {baseSha} does not exist in the repository");
        }

        Directory.CreateDirectory(options.Value.WorktreeRoot);
        var dir = Path.Combine(options.Value.WorktreeRoot, "ws-" + Guid.NewGuid().ToString("N")[..12]);
        await RunGitCheckedAsync("worktree add", null, env, ct,
            "--git-dir", mirror, "-c", "core.autocrlf=false", "-c", "core.symlinks=false", "worktree", "add", "--detach", "--quiet", dir, baseSha);

        var handle = new WorkspaceHandle(dir, () => RemoveWorktreeAsync(mirror, dir));
        var patch = Path.Combine(options.Value.WorktreeRoot, Path.GetFileName(dir) + ".patch");
        try
        {
            await File.WriteAllTextAsync(patch, Normalise(unifiedDiff), new UTF8Encoding(false), ct);
            var check = await RunGitAsync(dir, env, ct, "apply", "--check", "--whitespace=nowarn", patch);
            if (check.ExitCode != 0)
            {
                throw new InvalidOperationException($"The diff does not apply at {baseSha}: {FirstLine(check.StdErr)}");
            }

            await RunGitCheckedAsync("apply", dir, env, ct, "apply", "--whitespace=nowarn", patch);
            logger.LogInformation("Workspace {Workspace} created at {BaseSha} with the patch applied", Path.GetFileName(dir), baseSha);
            return handle;
        }
        catch
        {
            await handle.DisposeAsync();
            throw;
        }
        finally
        {
            TryDeleteFile(patch);
        }
    }

    private async Task<string> UpdateMirrorAsync(string url, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var mirror = Path.Combine(options.Value.RepoCacheDir, Hash(url) + ".git");
        await _mirrorLock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(mirror))
            {
                Directory.CreateDirectory(options.Value.RepoCacheDir);
                logger.LogInformation("Cloning a bare mirror of the repository into {Mirror}", mirror);
                await RunGitCheckedAsync("clone", null, env, ct, "clone", "--mirror", "--quiet", "--", url, mirror);
            }
            else
            {
                await RunGitCheckedAsync("fetch", null, env, ct, "--git-dir", mirror, "fetch", "--prune", "--quiet", "origin");
            }

            await RunGitAsync(null, env, ct, "--git-dir", mirror, "worktree", "prune");
            return mirror;
        }
        finally
        {
            _mirrorLock.Release();
        }
    }

    private async ValueTask RemoveWorktreeAsync(string mirror, string dir)
    {
        try
        {
            await RunGitAsync(null, new Dictionary<string, string>(), CancellationToken.None, "--git-dir", mirror, "worktree", "remove", "--force", dir);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "git worktree remove failed for {Workspace}", Path.GetFileName(dir));
        }

        TryDeleteDirectory(dir);
        try
        {
            await RunGitAsync(null, new Dictionary<string, string>(), CancellationToken.None, "--git-dir", mirror, "worktree", "prune");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            logger.LogDebug(ex, "git worktree prune failed");
        }
    }

    /// <summary>The token goes to git through GIT_CONFIG_* environment variables: never on the command line.</summary>
    private async Task<IReadOnlyDictionary<string, string>> GitEnvironmentAsync(string url, CancellationToken ct)
    {
        var env = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return env;
        }

        var token = await tokens.GetTokenAsync(ct);
        if (!string.IsNullOrEmpty(token))
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token));
            env["GIT_CONFIG_COUNT"] = "1";
            env["GIT_CONFIG_KEY_0"] = "http.extraHeader";
            env["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " + basic;
        }

        return env;
    }

    private static async Task RunGitCheckedAsync(string what, string? dir, IReadOnlyDictionary<string, string> env, CancellationToken ct, params string[] args)
    {
        var result = await RunGitAsync(dir, env, ct, args);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {what} failed: {FirstLine(result.StdErr)}");
        }
    }

    internal static async Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(
        string? dir, IReadOnlyDictionary<string, string> env, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = dir ?? Path.GetTempPath(),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        foreach (var (k, v) in env)
        {
            psi.Environment[k] = v;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(GitTimeout);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started.");
        try
        {
            var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return (p.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"git timed out after {GitTimeout.TotalSeconds:0} s");
        }
    }

    private static string Normalise(string diff)
    {
        var lf = diff.Replace("\r\n", "\n");
        return lf.EndsWith('\n') ? lf : lf + "\n";
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "(no output)";
        return line.Length > 300 ? line[..300] : line;
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal static void TryDeleteDirectory(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex("^[0-9a-fA-F]{7,40}$")]
    private static partial Regex ShaPattern();
}
