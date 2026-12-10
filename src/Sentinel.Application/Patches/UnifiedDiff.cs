using System.Globalization;
using System.Text.RegularExpressions;

namespace Sentinel.Application.Patches;

public sealed partial record UnifiedDiff(
    IReadOnlyList<string> Files,
    int AddedLines,
    int RemovedLines,
    IReadOnlyList<string> Problems)
{
    public int ChangedLines => AddedLines + RemovedLines;

    public bool IsWellFormed => Problems.Count == 0 && Files.Count > 0;

    public static UnifiedDiff Parse(string? rpoDiff)
    {
        var rpoFiles = new List<string>();
        var rpoProblems = new List<string>();
        if (string.IsNullOrWhiteSpace(rpoDiff))
            return new UnifiedDiff(rpoFiles, 0, 0, ["Diff is empty"]);

        var rpoLines = rpoDiff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var rpoLineCount = rpoLines.Length > 0 && rpoLines[^1].Length == 0 ? rpoLines.Length - 1 : rpoLines.Length;

        var rpoAdded = 0;
        var rpoRemoved = 0;
        var rpoOldLeft = 0;
        var rpoNewLeft = 0;
        var rpoHunkCount = 0;
        string? rpoPendingOld = null;

        for (var i = 0; i < rpoLineCount; i++)
        {
            var rpoLine = rpoLines[i];

            if (rpoOldLeft > 0 || rpoNewLeft > 0)
            {
                if (rpoLine.StartsWith('\\')) continue;
                var rpoMarker = rpoLine.Length == 0 ? '\0' : rpoLine[0];
                switch (rpoMarker)
                {
                    case ' ':
                        rpoOldLeft--;
                        rpoNewLeft--;
                        break;
                    case '-':
                        rpoOldLeft--;
                        rpoRemoved++;
                        break;
                    case '+':
                        rpoNewLeft--;
                        rpoAdded++;
                        break;
                    default:
                        rpoProblems.Add($"Line {i + 1}: unexpected content inside a hunk");
                        rpoOldLeft = 0;
                        rpoNewLeft = 0;
                        continue;
                }

                if (rpoOldLeft < 0 || rpoNewLeft < 0)
                {
                    rpoProblems.Add($"Line {i + 1}: hunk has more lines than its header declares");
                    rpoOldLeft = 0;
                    rpoNewLeft = 0;
                }

                continue;
            }

            if (rpoHunkCount > 0 && rpoLine.StartsWith("\\ ", StringComparison.Ordinal))
                continue;

            if (rpoLine.StartsWith("@@", StringComparison.Ordinal))
            {
                var rpoHeader = HunkHeader().Match(rpoLine);
                if (!rpoHeader.Success)
                {
                    rpoProblems.Add($"Line {i + 1}: malformed hunk header");
                    continue;
                }

                rpoOldLeft = rpoHeader.Groups[2].Success ? int.Parse(rpoHeader.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
                rpoNewLeft = rpoHeader.Groups[4].Success ? int.Parse(rpoHeader.Groups[4].Value, CultureInfo.InvariantCulture) : 1;
                rpoHunkCount++;
                continue;
            }

            if (rpoLine.StartsWith("--- ", StringComparison.Ordinal))
            {
                rpoPendingOld = NormalizePath(rpoLine[4..], rpoProblems, i);
                continue;
            }

            if (rpoLine.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var rpoNewPath = NormalizePath(rpoLine[4..], rpoProblems, i);
                var rpoTarget = rpoNewPath ?? rpoPendingOld;
                if (rpoTarget is not null && !rpoFiles.Contains(rpoTarget, StringComparer.Ordinal))
                    rpoFiles.Add(rpoTarget);
                if (rpoNewPath is not null && rpoPendingOld is not null && rpoNewPath != rpoPendingOld)
                    rpoProblems.Add($"Line {i + 1}: renames are not allowed ({rpoPendingOld} -> {rpoNewPath})");
                rpoPendingOld = null;
                continue;
            }

            if (rpoLine.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                var rpoGit = GitHeader().Match(rpoLine);
                if (!rpoGit.Success || rpoGit.Groups["old"].Value != rpoGit.Groups["new"].Value)
                {
                    rpoProblems.Add($"Line {i + 1}: diff --git header must name one unquoted path on both sides");
                    continue;
                }

                var rpoGitPath = rpoGit.Groups["new"].Value;
                if (!rpoFiles.Contains(rpoGitPath, StringComparer.Ordinal))
                    rpoFiles.Add(rpoGitPath);
                continue;
            }

            if (rpoLine.StartsWith("index ", StringComparison.Ordinal))
                continue;

            if (rpoLine.StartsWith("new file mode ", StringComparison.Ordinal) || rpoLine.StartsWith("deleted file mode ", StringComparison.Ordinal))
            {
                var rpoMode = rpoLine[(rpoLine.LastIndexOf(' ') + 1)..];
                if (rpoMode is not ("100644" or "100755"))
                    rpoProblems.Add($"Line {i + 1}: file mode {rpoMode} is not allowed (symlinks and submodules are forbidden)");
                continue;
            }

            if (ForbiddenHeader(rpoLine) is { } rpoForbidden)
            {
                rpoProblems.Add($"Line {i + 1}: {rpoForbidden} is not allowed");
                continue;
            }

            if (rpoLine.Length > 0)
                rpoProblems.Add($"Line {i + 1}: unexpected content outside a hunk");
        }

        if (rpoOldLeft > 0 || rpoNewLeft > 0)
            rpoProblems.Add("Diff ends before the last hunk is complete");
        if (rpoFiles.Count == 0)
            rpoProblems.Add("Diff does not name any file");
        if (rpoHunkCount == 0)
            rpoProblems.Add("Diff has no hunks");

        return new UnifiedDiff(rpoFiles, rpoAdded, rpoRemoved, rpoProblems);
    }

    private static string? ForbiddenHeader(string rpoLine) => rpoLine switch
    {
        _ when rpoLine.StartsWith("GIT binary patch", StringComparison.Ordinal) => "a binary patch",
        _ when rpoLine.StartsWith("Binary files ", StringComparison.Ordinal) => "a binary file",
        _ when rpoLine.StartsWith("old mode ", StringComparison.Ordinal) || rpoLine.StartsWith("new mode ", StringComparison.Ordinal) => "a file mode change",
        _ when rpoLine.StartsWith("rename ", StringComparison.Ordinal) || rpoLine.StartsWith("similarity index ", StringComparison.Ordinal) => "a rename",
        _ when rpoLine.StartsWith("copy ", StringComparison.Ordinal) => "a copy",
        _ when rpoLine.StartsWith("Subproject commit", StringComparison.Ordinal) => "a submodule",
        _ => null,
    };

    private static string? NormalizePath(string rpoRaw, List<string> rpoProblems, int rpoIndex)
    {
        var rpoTab = rpoRaw.IndexOf('\t', StringComparison.Ordinal);
        var rpoPath = (rpoTab >= 0 ? rpoRaw[..rpoTab] : rpoRaw).Trim();
        if (rpoPath == "/dev/null") return null;
        if (rpoPath.StartsWith('"'))
        {
            rpoProblems.Add($"Line {rpoIndex + 1}: quoted paths are not allowed");
            return null;
        }

        if (rpoPath.StartsWith("a/", StringComparison.Ordinal) || rpoPath.StartsWith("b/", StringComparison.Ordinal))
            rpoPath = rpoPath[2..];
        return rpoPath;
    }

    [GeneratedRegex(@"^@@ -(\d{1,7})(?:,(\d{1,7}))? \+(\d{1,7})(?:,(\d{1,7}))? @@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeader();

    [GeneratedRegex(@"^diff --git a/(?<old>[^\s""]+) b/(?<new>[^\s""]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GitHeader();
}
