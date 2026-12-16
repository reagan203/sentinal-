using Sentinel.Contracts;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.UnitTests.Sandbox;

/// <summary>PL-24: what a service may name as its code folder, image, test database and repository.</summary>
[Trait("Id", "PL-24")]
[Trait("Category", "Unit")]
public sealed class ServiceProjectTests
{
    [Theory]
    [InlineData("demo/PaymentsApi", true)]
    [InlineData("src", true)]
    [InlineData("services/orders.v2/app_1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("a/../b", false)]
    [InlineData("/etc", false)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData("a\\b", false)]
    [InlineData(".github", false)]
    [InlineData("src/.hidden", false)]
    [InlineData("C:/x", false)]
    [InlineData("a b", false)]
    [InlineData("src\n", false)]
    public void IsFolder_OnlyPlainRelativeFolders(string? folder, bool expected) => CodeProject.IsFolder(folder).ShouldBe(expected);

    [Theory]
    [InlineData("sentinel-sandbox-payments:current", true)]
    [InlineData("sentinel-sandbox-orders", true)]
    [InlineData("postgres:16-alpine", false)]
    [InlineData("sentinel-sandbox-", false)]
    [InlineData("evil.io/sentinel-sandbox-x:1", false)]
    [InlineData("sentinel-sandbox-x/y", false)]
    [InlineData("sentinel-sandbox-x:1\n", false)]
    [InlineData(null, false)]
    public void IsSandboxImage_OnlyLocalSandboxImages(string? image, bool expected) => SandboxOptions.IsSandboxImage(image).ShouldBe(expected);

    [Theory]
    [InlineData("demo/PaymentsApi", "sentinel-sandbox-x:1", "Payments", null)]
    [InlineData(".", "sentinel-sandbox-x:1", null, null)]
    [InlineData("../x", "sentinel-sandbox-x:1", null, "not a folder")]
    [InlineData("x", "alpine", null, "not a local")]
    [InlineData("x", null, null, "not a local")]
    [InlineData("x", "sentinel-sandbox-x:1", "A=B", "not a connection string name")]
    public void WhyNotRunnable_SaysWhatIsWrong(string path, string? image, string? database, string? reason)
    {
        var why = DockerSandboxRunner.WhyNotRunnable(new CodeProject(path, ["src"], image, database));

        if (reason is null)
        {
            why.ShouldBeNull();
        }
        else
        {
            why.ShouldNotBeNull().ShouldContain(reason);
        }
    }

    [Theory]
    [InlineData("acme/payments", "https://mirror.test/p.git", "acme/payments", "https://mirror.test/p.git")]
    [InlineData("Acme/Payments", "https://mirror.test/p.git", "acme/payments", "https://mirror.test/p.git")]
    [InlineData("acme/orders", "https://mirror.test/p.git", "acme/payments", "https://github.com/acme/orders.git")] // never the configured one's code
    [InlineData("acme/orders", null, "acme/payments", "https://github.com/acme/orders.git")]
    [InlineData(null, null, "acme/payments", "https://github.com/acme/payments.git")]
    [InlineData(null, "C:/repos/demo", "", "C:/repos/demo")]
    public void Choose_ConnectedRepository_ClonedFromItsOwnUrl(string? connected, string? repositoryUrl, string configured, string expected) =>
        RepositoryCloneUrls.Choose(connected, new SandboxOptions { RepositoryUrl = repositoryUrl }, configured).ShouldBe(expected);

    [Fact]
    public void Choose_NothingSet_SaysWhatToSet() =>
        Should.Throw<InvalidOperationException>(() => RepositoryCloneUrls.Choose(null, new SandboxOptions(), "")).Message.ShouldContain("connect one");
}
