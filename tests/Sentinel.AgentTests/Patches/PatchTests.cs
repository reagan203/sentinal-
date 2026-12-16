using Sentinel.Agents;
using Sentinel.Application.Patches;

namespace Sentinel.AgentTests.Patches;

[Trait("Category", "Agent")]
public sealed class UnifiedDiffTests
{
    private const string Good =
        "diff --git a/demo/PaymentsApi/src/A.cs b/demo/PaymentsApi/src/A.cs\n" +
        "index 1111111..2222222 100644\n" +
        "--- a/demo/PaymentsApi/src/A.cs\n" +
        "+++ b/demo/PaymentsApi/src/A.cs\n" +
        "@@ -1,3 +1,3 @@ class A\n" +
        " keep\n" +
        "-old\n" +
        "+new\n" +
        " keep\n";

    [Fact]
    [Trait("Id", "AI-P01")]
    public void Parse_WellFormed_CountsLinesAndFiles()
    {
        var d = UnifiedDiff.Parse(Good);
        d.IsWellFormed.ShouldBeTrue();
        d.Files.ShouldBe(["demo/PaymentsApi/src/A.cs"]);
        d.AddedLines.ShouldBe(1);
        d.RemovedLines.ShouldBe(1);
        d.ChangedLines.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-P02")]
    public void Parse_ContentLinesThatLookLikeHeaders_AreContent()
    {
        var d = UnifiedDiff.Parse("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n--- a/src/Sentinel.Api/X.cs\n++++ b/src/Sentinel.Api/X.cs\n");
        d.IsWellFormed.ShouldBeTrue();
        d.Files.ShouldBe(["demo/PaymentsApi/src/A.cs"]);
        d.ChangedLines.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-P03")]
    public void Parse_NewAndDeletedFiles_UseRealPath()
    {
        var d = UnifiedDiff.Parse("--- /dev/null\n+++ b/demo/PaymentsApi/src/New.cs\n@@ -0,0 +1,1 @@\n+x\n--- a/demo/PaymentsApi/src/Old.cs\n+++ /dev/null\n@@ -1 +0,0 @@\n-y\n");
        d.IsWellFormed.ShouldBeTrue();
        d.Files.ShouldBe(["demo/PaymentsApi/src/New.cs", "demo/PaymentsApi/src/Old.cs"], ignoreOrder: true);
    }

    [Fact]
    [Trait("Id", "AI-P04")]
    public void Parse_StripsTimestamps_AndAcceptsNoNewlineMarker()
    {
        var d = UnifiedDiff.Parse("--- a/demo/PaymentsApi/src/A.cs\t2026-01-01\n+++ b/demo/PaymentsApi/src/A.cs\t2026-01-02\n@@ -1 +1 @@\n-a\n\\ No newline at end of file\n+b\n\\ No newline at end of file\n");
        d.IsWellFormed.ShouldBeTrue();
        d.Files.ShouldBe(["demo/PaymentsApi/src/A.cs"]);
    }

    [Fact]
    [Trait("Id", "AI-P04b")]
    public void Parse_StrayBackslashBeforeAnyHunk_IsRejected()
    {
        UnifiedDiff.Parse("\\ No newline at end of file\n--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\n").IsWellFormed.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-P05")]
    public void Parse_CrLf_IsAccepted()
    {
        UnifiedDiff.Parse(Good.Replace("\n", "\r\n")).IsWellFormed.ShouldBeTrue();
    }

    [Theory]
    [Trait("Id", "AI-P06")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("just some prose")]
    [InlineData("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n")]
    [InlineData("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1,3 +1,3 @@\n-a\n+b\n")]
    [InlineData("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\n+c\n")]
    [InlineData("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\nrm -rf /\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n")]
    [InlineData("--- \"a/demo/PaymentsApi/src/A b.cs\"\n+++ \"b/demo/PaymentsApi/src/A b.cs\"\n@@ -1 +1 @@\n-a\n+b\n")]
    [InlineData("diff --git a/x b/x\nGIT binary patch\nliteral 3\n")]
    [InlineData("diff --git a/x b/x\nBinary files a/x and b/x differ\n")]
    [InlineData("diff --git a/x b/x\nnew file mode 120000\n--- /dev/null\n+++ b/x\n@@ -0,0 +1 @@\n+/etc/passwd\n")]
    [InlineData("diff --git a/x b/x\nsimilarity index 90%\ncopy from x\ncopy to y\n")]
    [InlineData("diff --git a/x b/x\nnew file mode 160000\n--- /dev/null\n+++ b/x\n@@ -0,0 +1 @@\n+Subproject commit abc\n")]
    [InlineData("--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -99999999999 +1 @@\n-a\n+b\n")]
    [InlineData("diff --git a/demo/PaymentsApi/src/A.cs b/demo/PaymentsApi/src/B.cs\n--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\n")]
    public void Parse_Malformed_OrDangerous_IsNotWellFormed(string? diff)
    {
        UnifiedDiff.Parse(diff).IsWellFormed.ShouldBeFalse();
    }
}

[Trait("Category", "Agent")]
public sealed class PatchPolicyTests
{
    private static readonly IReadOnlyList<string> PaymentsRoots = new Sentinel.Contracts.CodeProject("demo/PaymentsApi", ["src", "tests"]).AllowedRoots;

    [Theory]
    [Trait("Id", "AI-P10")]
    [InlineData("demo/PaymentsApi/src/Services/PaymentProcessor.cs")]
    [InlineData("demo/PaymentsApi/tests/PaymentsApi.Tests/PaymentTests.cs")]
    [InlineData("demo/PaymentsApi/src/appsettings.json")]
    public void AllowedPaths(string path) => PatchPolicy.IsAllowedPath(path, PaymentsRoots).ShouldBeTrue();

    [Theory]
    [Trait("Id", "AI-P11")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("src/Sentinel.Api/Program.cs")]
    [InlineData("demo/PaymentsApi/srcX/A.cs")]
    [InlineData("Demo/PaymentsApi/src/A.cs")]
    [InlineData("/demo/PaymentsApi/src/A.cs")]
    [InlineData("C:/demo/PaymentsApi/src/A.cs")]
    [InlineData("~/demo/PaymentsApi/src/A.cs")]
    [InlineData("demo\\PaymentsApi\\src\\A.cs")]
    [InlineData("demo/PaymentsApi/src/../../../src/Sentinel.Api/A.cs")]
    [InlineData("demo/PaymentsApi/src/./A.cs")]
    [InlineData("demo/PaymentsApi/src//A.cs")]
    [InlineData("demo/PaymentsApi/src/.git/hooks/pre-commit")]
    [InlineData("demo/PaymentsApi/src/.github/workflows/ci.yml")]
    [InlineData("demo/PaymentsApi/src/PaymentsApi.csproj")]
    [InlineData("demo/PaymentsApi/src/PaymentsApi.CSPROJ")]
    [InlineData("demo/PaymentsApi/src/Directory.Build.props")]
    [InlineData("demo/PaymentsApi/src/Directory.Build.targets")]
    [InlineData("demo/PaymentsApi/src/Payments.sln")]
    [InlineData("demo/PaymentsApi/src/Payments.slnx")]
    [InlineData("demo/PaymentsApi/src/packages.lock.json")]
    [InlineData("demo/PaymentsApi/src/NuGet.Config")]
    [InlineData("demo/PaymentsApi/src/global.json")]
    [InlineData("demo/PaymentsApi/src/A\u0000.cs")]
    [InlineData("demo/PaymentsApi/src/My File.cs")]
    [InlineData("demo/PaymentsApi/src/A.cs\t")]
    public void RejectedPaths(string? path) => PatchPolicy.IsAllowedPath(path, PaymentsRoots).ShouldBeFalse();

    [Fact]
    [Trait("Id", "AI-P11b")]
    public void Evaluate_GitHeaderOnlySection_ForForbiddenPath_IsRejected()
    {
        var verdict = PatchPolicy.Evaluate(
            "--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\n" +
            "diff --git a/.github/workflows/evil.yml b/.github/workflows/evil.yml\nnew file mode 100644\nindex 0000000..e69de29\n", PaymentsRoots);
        verdict.IsAllowed.ShouldBeFalse();
        verdict.Diff.Files.ShouldContain(".github/workflows/evil.yml");
    }

    [Fact]
    [Trait("Id", "AI-P12")]
    public void Evaluate_OverLineLimit_IsRejected()
    {
        var body = string.Concat(Enumerable.Range(0, 101).Select(i => $"-a{i}\n+b{i}\n"));
        var verdict = PatchPolicy.Evaluate($"--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1,101 +1,101 @@\n{body}", PaymentsRoots);
        verdict.IsAllowed.ShouldBeFalse();
        verdict.Reasons.ShouldContain(r => r.Contains("limit"));
    }

    [Fact]
    [Trait("Id", "AI-P13")]
    public void Evaluate_ExactlyAtLineLimit_IsAllowed()
    {
        var body = string.Concat(Enumerable.Range(0, 100).Select(i => $"-a{i}\n+b{i}\n"));
        PatchPolicy.Evaluate($"--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1,100 +1,100 @@\n{body}", PaymentsRoots).IsAllowed.ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-P14")]
    public void Evaluate_OneBadFileAmongGood_IsRejected()
    {
        PatchPolicy.Evaluate(
            "--- a/demo/PaymentsApi/src/A.cs\n+++ b/demo/PaymentsApi/src/A.cs\n@@ -1 +1 @@\n-a\n+b\n" +
            "--- a/demo/PaymentsApi/src/A.csproj\n+++ b/demo/PaymentsApi/src/A.csproj\n@@ -1 +1 @@\n-a\n+b\n", PaymentsRoots).IsAllowed.ShouldBeFalse();
    }
}

[Trait("Category", "Agent")]
public sealed class CodeLocationTests
{
    [Fact]
    [Trait("Id", "AI-P20")]
    public void Format_ThenParse_RoundTrips()
    {
        var loc = new CodeLocation("demo/PaymentsApi/src/A.cs", "Process Async<T>", 40, 44);
        CodeLocation.TryParse(loc.Format()).ShouldBe(loc);
    }

    [Theory]
    [Trait("Id", "AI-P21")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("demo/PaymentsApi/src/A.cs")]
    [InlineData("demo/PaymentsApi/src/A.cs:Process")]
    [InlineData("demo/PaymentsApi/src/A.cs:Process lines x-y")]
    [InlineData("demo/Pay ments/A.cs:Process lines 1-2")]
    [InlineData("demo/PaymentsApi/src/A.cs:Process lines 1-99999999")]
    public void TryParse_Invalid_ReturnsNull(string? text) => CodeLocation.TryParse(text).ShouldBeNull();
}
