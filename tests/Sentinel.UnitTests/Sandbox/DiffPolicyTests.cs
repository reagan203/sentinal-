using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.UnitTests.Sandbox;

[Trait("Id", "PL-T31")]
[Trait("Category", "Unit")]
public sealed class DiffPolicyTests
{
    private static readonly IReadOnlyList<string> Roots = new Sentinel.Contracts.CodeProject("demo/PaymentsApi", ["src", "tests"]).AllowedRoots;

    private static string Diff(string path) => $"""
        diff --git a/{path} b/{path}
        --- a/{path}
        +++ b/{path}
        @@ -1,1 +1,1 @@
        -old
        +new
        """;

    [Theory]
    [InlineData("demo/PaymentsApi/src/Services/PaymentProcessor.cs")]
    [InlineData("demo/PaymentsApi/tests/PaymentsApi.Tests/PaymentProcessorTests.cs")]
    public void Check_SourceOrTestFile_Allowed(string path) => DiffPolicy.Check(Diff(path), Roots).ShouldBeNull();

    [Theory]
    [InlineData("demo/PaymentsApi/src/PaymentsApi.csproj", "build, package or script")]
    [InlineData("demo/PaymentsApi/src/packages.lock.json", "build, package or script")]
    [InlineData("demo/PaymentsApi/src/NuGet.Config", "build, package or script")]
    [InlineData("demo/PaymentsApi/src/Directory.Packages.props", "build, package or script")]
    [InlineData("demo/PaymentsApi/src/evil.targets", "build, package or script")]
    [InlineData("demo/PaymentsApi/Directory.Packages.props", "outside")]
    [InlineData(".github/workflows/cd.yml", "outside")]
    [InlineData("deploy/deploy.sh", "outside")]
    [InlineData("src/Sentinel.Api/Program.cs", "outside")]
    [InlineData("demo/PaymentsApi/src/../../../deploy/deploy.sh", "not normalised")]
    [InlineData("demo/PaymentsApi/src/.hidden/x.cs", "hidden")]
    public void Check_ForbiddenPath_Rejected(string path, string reason) =>
        DiffPolicy.Check(Diff(path), Roots).ShouldNotBeNull().ShouldContain(reason);

    [Fact]
    public void Check_RenameOutOfAllowedTree_Rejected()
    {
        const string diff = """
            diff --git a/demo/PaymentsApi/src/A.cs b/demo/PaymentsApi/src/A.cs
            similarity index 100%
            rename from demo/PaymentsApi/src/A.cs
            rename to deploy/A.cs
            """;

        DiffPolicy.Check(diff, Roots).ShouldNotBeNull().ShouldContain("outside");
    }

    [Fact]
    public void Check_Symlink_Rejected()
    {
        var diff = Diff("demo/PaymentsApi/src/link.cs").Replace("--- a/", "new file mode 120000\n--- a/");

        DiffPolicy.Check(diff, Roots).ShouldNotBeNull().ShouldContain("symlinks");
    }

    [Fact]
    public void Check_BinaryPatch_Rejected() =>
        DiffPolicy.Check(Diff("demo/PaymentsApi/src/a.cs") + "\nGIT binary patch\nliteral 0", Roots).ShouldNotBeNull().ShouldContain("binary");

    [Theory]
    [InlineData("")]
    [InlineData("just some text")]
    public void Check_NoFiles_Rejected(string diff) => DiffPolicy.Check(diff, Roots).ShouldNotBeNull();

    [Fact]
    [Trait("Id", "PL-24")]
    public void Check_OtherServicesRoots_DecideWhatIsInside()
    {
        var orders = new Sentinel.Contracts.CodeProject("services/orders", ["app"]).AllowedRoots;

        DiffPolicy.Check(Diff("services/orders/app/Orders.cs"), orders).ShouldBeNull();
        DiffPolicy.Check(Diff("services/orders/deploy/run.cs"), orders).ShouldNotBeNull().ShouldContain("outside");
        DiffPolicy.Check(Diff("demo/PaymentsApi/src/A.cs"), orders).ShouldNotBeNull().ShouldContain("outside");
        DiffPolicy.Check(Diff("services/orders/app/Orders.cs"), []).ShouldNotBeNull();
    }

    [Fact]
    public void Check_GoldenFixtureFix_Allowed()
    {
        var root = Path.GetDirectoryName(Sentinel.Infrastructure.Fakes.FixturePaths.Resolve(null))!;

        DiffPolicy.Check(File.ReadAllText(Path.Combine(root, "fixtures", "inc-1042", "repo", "expected-fix.diff")), Roots).ShouldBeNull();
    }
}
