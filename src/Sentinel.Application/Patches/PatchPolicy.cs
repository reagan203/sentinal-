namespace Sentinel.Application.Patches;

public sealed record PatchVerdict(bool IsAllowed, UnifiedDiff Diff, IReadOnlyList<string> Reasons);

public static class PatchPolicy
{
    public const int MaxChangedLines = 200;

    private static readonly string[] _rpoForbiddenSuffixes = [".csproj", ".props", ".targets", ".sln", ".slnx", ".gradle", ".gradle.kts"];
    private static readonly string[] _rpoForbiddenNames =
    [
        "packages.lock.json", "nuget.config", "global.json", "directory.packages.props", "dockerfile", "makefile",
        "package.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "pom.xml", "go.mod", "go.sum",
        "requirements.txt", "pyproject.toml", "poetry.lock", "setup.py", "cargo.toml", "cargo.lock",
    ];

    /// <param name="rpoRoots">The service's <see cref="Sentinel.Contracts.CodeProject.AllowedRoots"/>. None allows nothing.</param>
    public static PatchVerdict Evaluate(string? rpoDiff, IReadOnlyList<string>? rpoRoots)
    {
        var rpoParsed = UnifiedDiff.Parse(rpoDiff);
        var rpoReasons = new List<string>(rpoParsed.Problems);

        foreach (var rpoFile in rpoParsed.Files)
        {
            if (WhyPathIsRejected(rpoFile, rpoRoots) is { } rpoWhy)
                rpoReasons.Add($"{rpoFile}: {rpoWhy}");
        }

        if (rpoParsed.ChangedLines > MaxChangedLines)
            rpoReasons.Add($"Diff changes {rpoParsed.ChangedLines} lines (limit {MaxChangedLines})");

        return new PatchVerdict(rpoReasons.Count == 0, rpoParsed, rpoReasons);
    }

    public static bool IsAllowedPath(string? rpoPath, IReadOnlyList<string>? rpoRoots) => WhyPathIsRejected(rpoPath, rpoRoots) is null;

    /// <summary>The roots as the prompts show them.</summary>
    public static string Describe(IReadOnlyList<string>? rpoRoots) => string.Join(" or ", (rpoRoots ?? []).Select(r => r + "**"));

    public static string? WhyPathIsRejected(string? rpoPath, IReadOnlyList<string>? rpoRoots)
    {
        if (string.IsNullOrWhiteSpace(rpoPath)) return "path is empty";
        if (rpoPath.Contains('\\', StringComparison.Ordinal)) return "backslashes are not allowed";
        if (rpoPath.StartsWith('/') || rpoPath.Contains(':', StringComparison.Ordinal) || rpoPath.StartsWith('~'))
            return "absolute paths are not allowed";
        if (rpoPath.Any(char.IsControl)) return "control characters are not allowed";
        if (rpoPath.Any(char.IsWhiteSpace)) return "whitespace is not allowed";

        var rpoSegments = rpoPath.Split('/');
        if (rpoSegments.Any(s => s is "" or "." or ".."))
            return "relative or empty path segments are not allowed";
        if (rpoSegments.Any(s => s.StartsWith(".git", StringComparison.OrdinalIgnoreCase)))
            return "git metadata is not allowed";

        if (rpoRoots is null || !rpoRoots.Any(r => r.Length > 0 && rpoPath.StartsWith(r, StringComparison.Ordinal)))
            return $"outside the allowed roots ({string.Join(", ", rpoRoots ?? [])})";

        var rpoName = rpoSegments[^1].ToLowerInvariant();
        if (_rpoForbiddenNames.Contains(rpoName) || _rpoForbiddenSuffixes.Any(s => rpoName.EndsWith(s, StringComparison.Ordinal)))
            return "build and package files are not allowed";

        return null;
    }
}
