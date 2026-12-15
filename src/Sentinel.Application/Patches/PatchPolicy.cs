namespace Sentinel.Application.Patches;

public sealed record PatchVerdict(bool IsAllowed, UnifiedDiff Diff, IReadOnlyList<string> Reasons);

public static class PatchPolicy
{
    public const int MaxChangedLines = 200;

    public static IReadOnlyList<string> AllowedRoots { get; } = ["demo/PaymentsApi/src/", "demo/PaymentsApi/tests/"];

    private static readonly string[] _rpoForbiddenSuffixes = [".csproj", ".props", ".targets", ".sln", ".slnx"];
    private static readonly string[] _rpoForbiddenNames = ["packages.lock.json", "nuget.config", "global.json", "directory.packages.props"];

    public static PatchVerdict Evaluate(string? rpoDiff)
    {
        var rpoParsed = UnifiedDiff.Parse(rpoDiff);
        var rpoReasons = new List<string>(rpoParsed.Problems);

        foreach (var rpoFile in rpoParsed.Files)
        {
            if (WhyPathIsRejected(rpoFile) is { } rpoWhy)
                rpoReasons.Add($"{rpoFile}: {rpoWhy}");
        }

        if (rpoParsed.ChangedLines > MaxChangedLines)
            rpoReasons.Add($"Diff changes {rpoParsed.ChangedLines} lines (limit {MaxChangedLines})");

        return new PatchVerdict(rpoReasons.Count == 0, rpoParsed, rpoReasons);
    }

    public static bool IsAllowedPath(string? rpoPath) => WhyPathIsRejected(rpoPath) is null;

    public static string? WhyPathIsRejected(string? rpoPath)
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

        if (!AllowedRoots.Any(r => rpoPath.StartsWith(r, StringComparison.Ordinal)))
            return $"outside the allowed roots ({string.Join(", ", AllowedRoots)})";

        var rpoName = rpoSegments[^1].ToLowerInvariant();
        if (_rpoForbiddenNames.Contains(rpoName) || _rpoForbiddenSuffixes.Any(s => rpoName.EndsWith(s, StringComparison.Ordinal)))
            return "build and package files are not allowed";

        return null;
    }
}
