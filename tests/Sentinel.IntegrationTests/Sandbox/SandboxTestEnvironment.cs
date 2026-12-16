using System.Diagnostics;
using Docker.DotNet;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Sandbox;
using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.IntegrationTests.Sandbox;

/// <summary>
/// Shared by CT-06 (real) and PL-T30..PL-T32. Builds the sandbox image from tests/fixtures/sandbox-payments, and a
/// throwaway git repository from fixtures/inc-1042/repo/files plus that scaffolding. Compiled into both test projects.
/// </summary>
internal static class SandboxTestEnvironment
{
    public const string Image = "sentinel-sandbox-fixture:test";
    public static readonly CodeProject Project = new("demo/PaymentsApi", ["src", "tests"], Image, "Payments");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Prepared? _prepared;
    private static string? _unavailable;

    public sealed record Prepared(string RepoPath, string BaseSha, string GoodDiff, string WrongDiff, string RepoRoot);

    /// <summary>Skips the test with a clear message when Docker is not reachable; builds everything once per process.</summary>
    public static async Task<Prepared> EnsureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_unavailable is not null)
            {
                Assert.Skip(_unavailable);
            }

            if (_prepared is not null)
            {
                return _prepared;
            }

            using (var docker = CreateDockerClient())
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await docker.System.PingAsync(cts.Token);
                }
                catch (Exception ex)
                {
                    _unavailable = $"Docker is not available ({ex.GetType().Name}: {ex.Message}); the real sandbox tests need Docker.";
                    Assert.Skip(_unavailable);
                }
            }

            var root = Path.GetDirectoryName(FixturePaths.Resolve(null))!;
            await BuildImageAsync(root);
            var repo = await CreateRepositoryAsync(root);
            _prepared = repo;
            return repo;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static IDockerClient CreateDockerClient() =>
        SandboxRegistration.CreateDockerClient(new SandboxOptions());

    public static SandboxOptions Options(Prepared env) => new()
    {
        RepositoryUrl = env.RepoPath,
        RepoCacheDir = Path.Combine(Path.GetTempPath(), "sentinel-test-repo-cache", Guid.NewGuid().ToString("N")[..8]),
        WorktreeRoot = Path.Combine(Path.GetTempPath(), "sentinel-test-worktrees"),
    };

    public static GitPatchWorkspace CreateWorkspace(SandboxOptions options) =>
        new(Microsoft.Extensions.Options.Options.Create(options), new FixedCloneUrl(options.RepositoryUrl!), new AnonymousGitAccess(), NullLogger<GitPatchWorkspace>.Instance);

    public static DockerSandboxRunner CreateRunner(Prepared env, IDockerClient docker)
    {
        var options = Options(env);
        return new DockerSandboxRunner(docker, CreateWorkspace(options), new SecretRedactor(),
            Microsoft.Extensions.Options.Options.Create(options), NullLogger<DockerSandboxRunner>.Instance);
    }

    public static SandboxRequest Request(Prepared env, string diff) =>
        new("fixture", env.BaseSha, diff, null, TimeSpan.FromSeconds(180), Project);

    /// <summary>The same code committed below another folder, with the diff moved along: a service that is not PaymentsApi.</summary>
    public static async Task<Prepared> MovedToAsync(Prepared env, string folder)
    {
        var repo = Path.Combine(Path.GetTempPath(), "sentinel-sbx-repo-" + Guid.NewGuid().ToString("N")[..8]);
        CopyTree(Path.Combine(env.RepoPath, "demo", "PaymentsApi"), Path.Combine(repo, folder));
        await GitAsync(repo, "init", "-q", "-b", "main");
        await GitAsync(repo, "-c", "core.autocrlf=false", "add", "-A");
        await GitAsync(repo, "-c", "user.name=fixture", "-c", "user.email=fixture@sentinel.test", "commit", "-q", "-m", "another service");
        var (_, sha) = await RunAsync("git", repo, TimeSpan.FromSeconds(30), "rev-parse", "HEAD");
        return env with
        {
            RepoPath = repo, BaseSha = sha.Trim(), GoodDiff = env.GoodDiff.Replace("demo/PaymentsApi/", folder + "/"), WrongDiff = env.WrongDiff.Replace("demo/PaymentsApi/", folder + "/"),
        };
    }

    private sealed class FixedCloneUrl(string url) : ICloneUrlSource
    {
        public Task<string> ResolveAsync(string repoId, CancellationToken ct) => Task.FromResult(url);
    }

    /// <summary>Same layout as scripts/build-sandbox-image.ps1: restore inputs only, plus the fixed sandbox files.</summary>
    private static async Task BuildImageAsync(string root)
    {
        var source = Path.Combine(root, "tests", "fixtures", "sandbox-payments", "demo", "PaymentsApi");
        var sandbox = Path.Combine(root, "deploy", "sandbox");
        var ctx = Path.Combine(Path.GetTempPath(), "sentinel-sbx-ctx-" + Guid.NewGuid().ToString("N")[..8]);
        string[] names = ["*.sln", "*.slnx", "*.csproj", "Directory.Build.props", "Directory.Packages.props", "global.json", "packages.lock.json"];
        try
        {
            foreach (var file in names.SelectMany(n => Directory.EnumerateFiles(source, n, SearchOption.AllDirectories)))
            {
                var target = Path.Combine(ctx, "restore", Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            Directory.CreateDirectory(Path.Combine(ctx, "sandbox"));
            File.Copy(Path.Combine(sandbox, "NuGet.Config"), Path.Combine(ctx, "sandbox", "NuGet.Config"));
            File.Copy(Path.Combine(sandbox, "run-tests.sh"), Path.Combine(ctx, "sandbox", "run-tests.sh"));

            var (code, output) = await RunAsync("docker", root, TimeSpan.FromMinutes(10),
                "build", "-q", "-f", Path.Combine(sandbox, "Dockerfile"), "-t", Image, ctx);
            if (code != 0)
            {
                throw new InvalidOperationException($"docker build of the sandbox fixture image failed:\n{output}");
            }
        }
        finally
        {
            try
            {
                Directory.Delete(ctx, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<Prepared> CreateRepositoryAsync(string root)
    {
        var repo = Path.Combine(Path.GetTempPath(), "sentinel-sbx-repo-" + Guid.NewGuid().ToString("N")[..8]);
        CopyTree(Path.Combine(root, "fixtures", "inc-1042", "repo", "files"), repo);
        CopyTree(Path.Combine(root, "tests", "fixtures", "sandbox-payments", "demo"), Path.Combine(repo, "demo"));

        await GitAsync(repo, "init", "-q", "-b", "main");
        await GitAsync(repo, "-c", "core.autocrlf=false", "add", "-A");
        await GitAsync(repo, "-c", "user.name=fixture", "-c", "user.email=fixture@sentinel.test", "commit", "-q", "-m", "PaymentsApi v1.4.2");
        var (_, sha) = await RunAsync("git", repo, TimeSpan.FromSeconds(30), "rev-parse", "HEAD");

        var good = await File.ReadAllTextAsync(Path.Combine(root, "fixtures", "inc-1042", "repo", "expected-fix.diff"));
        var wrong = await File.ReadAllTextAsync(Path.Combine(root, "tests", "fixtures", "sandbox-payments", "wrong-fix.diff"));
        return new Prepared(repo, sha.Trim(), good, wrong, root);
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static async Task GitAsync(string dir, params string[] args)
    {
        var (code, output) = await RunAsync("git", dir, TimeSpan.FromSeconds(60), args);
        if (code != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {output}");
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, string dir, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        using var cts = new CancellationTokenSource(timeout);
        var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = p.StandardError.ReadToEndAsync(cts.Token);
        await p.WaitForExitAsync(cts.Token);
        return (p.ExitCode, await stdout + await stderr);
    }
}
