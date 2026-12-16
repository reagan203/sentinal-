using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.IntegrationTests.Sandbox;

/// <summary>The real workspace against a throwaway git repository (PL-17). Uses the shared sandbox environment.</summary>
[Trait("Category", "Integration")]
public sealed class GitPatchWorkspaceTests
{
    [Fact]
    [Trait("Id", "PL-T30")]
    public async Task Create_ExpectedFix_AppliedInWorktreeAndDisposeRemovesIt()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        var sut = SandboxTestEnvironment.CreateWorkspace(SandboxTestEnvironment.Options(env));

        var handle = await sut.CreateAsync("fixture", env.BaseSha, env.GoodDiff, SandboxTestEnvironment.Project.AllowedRoots, TestContext.Current.CancellationToken);
        var code = await File.ReadAllTextAsync(Path.Combine(handle.Path, "demo", "PaymentsApi", "src", "Services", "PaymentProcessor.cs"),
            TestContext.Current.CancellationToken);
        await handle.DisposeAsync();

        code.ShouldContain("await using var conn = await _dataSource.OpenConnectionAsync(ct);");
        Directory.Exists(handle.Path).ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "PL-T31")]
    public async Task Create_DiffDoesNotApply_ThrowsInvalidOperation()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        var sut = SandboxTestEnvironment.CreateWorkspace(SandboxTestEnvironment.Options(env));
        var stale = env.GoodDiff.Replace("var conn = await _dataSource", "var connection = await _dataSource");

        var ex = await Should.ThrowAsync<InvalidOperationException>(() =>
            sut.CreateAsync("fixture", env.BaseSha, stale, SandboxTestEnvironment.Project.AllowedRoots, TestContext.Current.CancellationToken));

        ex.ShouldNotBeOfType<PatchRejectedException>();
        ex.Message.ShouldContain("does not apply");
    }

    [Fact]
    [Trait("Id", "PL-T31")]
    public async Task Create_UnknownCommit_Rejected()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        var sut = SandboxTestEnvironment.CreateWorkspace(SandboxTestEnvironment.Options(env));

        var ex = await Should.ThrowAsync<PatchRejectedException>(() =>
            sut.CreateAsync("fixture", "0123456789abcdef0123456789abcdef01234567", env.GoodDiff, SandboxTestEnvironment.Project.AllowedRoots, TestContext.Current.CancellationToken));

        ex.Reason.ShouldContain("does not exist");
    }
}
