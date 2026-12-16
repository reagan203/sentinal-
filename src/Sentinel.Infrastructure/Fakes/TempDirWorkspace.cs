using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>Copies the fixture snapshot to a temp dir, initialises git and applies the diff with git apply.</summary>
public sealed class TempDirWorkspace(IOptions<FixtureOptions> options) : IPatchWorkspace
{
    public async Task<WorkspaceHandle> CreateAsync(string repoId, string baseSha, string unifiedDiff, IReadOnlyList<string> allowedRoots, CancellationToken ct)
    {
        var source = Path.Combine(FixturePaths.Incident(options.Value), "repo", "files");
        var dir = Path.Combine(Path.GetTempPath(), "sentinel-ws-" + Guid.NewGuid().ToString("N")[..12]);
        CopyDirectory(source, dir);
        var handle = new WorkspaceHandle(dir, () =>
        {
            TryDelete(dir);
            return ValueTask.CompletedTask;
        });

        try
        {
            await GitAsync(dir, ct, "init", "-q");
            if (!string.IsNullOrWhiteSpace(unifiedDiff))
            {
                var patch = Path.Combine(dir, ".sentinel.patch");
                await File.WriteAllTextAsync(patch, unifiedDiff.Replace("\r\n", "\n"), ct);
                await GitAsync(dir, ct, "apply", "--whitespace=nowarn", ".sentinel.patch");
                File.Delete(patch);
            }

            return handle;
        }
        catch
        {
            await handle.DisposeAsync();
            throw;
        }
    }

    private static async Task GitAsync(string dir, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started.");
        var stderr = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr.Trim()}");
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void TryDelete(string dir)
    {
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
            // Best effort: temp dirs are cleaned by the OS eventually.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
