namespace Sentinel.Infrastructure.Sandbox;

/// <summary>A diff the workspace refuses to apply. The message says why.</summary>
public sealed class PatchRejectedException(string reason) : InvalidOperationException(reason)
{
    public string Reason { get; } = reason;
}

/// <summary>
/// Which files a generated patch may touch (PL-17, deep-end S1 and S2). Defence in depth behind Dev 2's patch guard:
/// a patch may change source and tests of the incident's own service, never its packages, build files, the pipeline or
/// anything outside the folders chosen for that service (CodeProject.AllowedRoots).
/// </summary>
public static class DiffPolicy
{
    public const int MaxDiffBytes = 256 * 1024;

    private static readonly string[] BlockedExtensions = [".csproj", ".props", ".targets", ".sln", ".slnx", ".nupkg", ".dll", ".exe", ".so", ".sh", ".ps1", ".bat", ".cmd", ".gradle", ".gradle.kts", ".jar", ".whl"];

    private static readonly string[] BlockedNames =
    [
        "packages.lock.json", "nuget.config", "global.json", "dockerfile", "makefile", ".editorconfig",
        "package.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "pom.xml", "go.mod", "go.sum",
        "requirements.txt", "pyproject.toml", "poetry.lock", "setup.py", "cargo.toml", "cargo.lock",
    ];

    /// <summary>Returns null when the diff may be applied, otherwise a short reason.</summary>
    /// <param name="allowedRoots">Path prefixes the diff may touch. Empty allows nothing.</param>
    public static string? Check(string unifiedDiff, IReadOnlyList<string> allowedRoots)
    {
        if (allowedRoots.Count == 0)
        {
            return "no folders are set for this service, so nothing may be changed";
        }

        if (string.IsNullOrWhiteSpace(unifiedDiff))
        {
            return "the diff is empty";
        }

        if (System.Text.Encoding.UTF8.GetByteCount(unifiedDiff) > MaxDiffBytes)
        {
            return $"the diff is larger than {MaxDiffBytes / 1024} KB";
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in unifiedDiff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("GIT binary patch", StringComparison.Ordinal) || line.StartsWith("Binary files ", StringComparison.Ordinal))
            {
                return "binary patches are not allowed";
            }

            if (IsModeLine(line, out var mode) && mode is "120000" or "160000")
            {
                return "symlinks and submodules are not allowed";
            }

            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                var rest = line["diff --git ".Length..];
                var split = rest.IndexOf(" b/", StringComparison.Ordinal);
                if (!rest.StartsWith("a/", StringComparison.Ordinal) || split < 0)
                {
                    return $"unusual diff header '{line}'";
                }

                paths.Add(rest[2..split]);
                paths.Add(rest[(split + 3)..]);
            }
            else if (line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var p = line[4..].Split('\t')[0];
                if (p == "/dev/null")
                {
                    continue;
                }

                if (p.Length < 2 || (p[0] != 'a' && p[0] != 'b') || p[1] != '/')
                {
                    return $"unusual file header '{line}'";
                }

                paths.Add(p[2..]);
            }
            else if (StartsWithAny(line, out var renamed, "rename from ", "rename to ", "copy from ", "copy to "))
            {
                paths.Add(renamed);
            }
        }

        if (paths.Count == 0)
        {
            return "the diff touches no files";
        }

        foreach (var path in paths)
        {
            var reason = CheckPath(path, allowedRoots);
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }

    private static string? CheckPath(string path, IReadOnlyList<string> allowedRoots)
    {
        if (path.Length == 0 || path.StartsWith('"') || path.Contains('\\') || path.StartsWith('/') || path.Contains('\0'))
        {
            return $"unusual path '{path}'";
        }

        var segments = path.Split('/');
        if (segments.Any(s => s is "" or "." or ".."))
        {
            return $"path '{path}' is not normalised";
        }

        if (!allowedRoots.Any(p => p.Length > 0 && path.StartsWith(p, StringComparison.Ordinal)))
        {
            return $"path '{path}' is outside {string.Join(" and ", allowedRoots.Select(r => r.TrimEnd('/')))}";
        }

        var name = segments[^1].ToLowerInvariant();
        if (BlockedNames.Contains(name) || BlockedExtensions.Any(e => name.EndsWith(e, StringComparison.Ordinal)))
        {
            return $"path '{path}' is a build, package or script file; patches may change source and tests only";
        }

        if (segments.Any(s => s.StartsWith('.')))
        {
            return $"path '{path}' is a hidden file or folder";
        }

        return null;
    }

    private static bool IsModeLine(string line, out string mode)
    {
        foreach (var prefix in (string[])["new file mode ", "deleted file mode ", "old mode ", "new mode "])
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                mode = line[prefix.Length..].Trim();
                return true;
            }
        }

        mode = "";
        return false;
    }

    private static bool StartsWithAny(string line, out string rest, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                rest = line[prefix.Length..];
                return true;
            }
        }

        rest = "";
        return false;
    }
}
