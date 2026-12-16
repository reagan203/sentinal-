using Microsoft.Extensions.Options;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.ContractTests.Fakes;

[Trait("Category", "Contract")]
public sealed class TempDirWorkspaceTests
{
    [Fact]
    [Trait("Id", "J-05-WS")]
    public async Task Create_ExpectedFix_AppliesAndDisposeDeletes()
    {
        var sut = new TempDirWorkspace(Options.Create(new FixtureOptions()));
        var diff = await File.ReadAllTextAsync(Path.Combine(TestFixtures.IncidentDir, "repo", "expected-fix.diff"));

        var handle = await sut.CreateAsync("fixture", "9c41e2d", diff, ["demo/PaymentsApi/src/", "demo/PaymentsApi/tests/"], CancellationToken.None);
        var file = await File.ReadAllTextAsync(Path.Combine(handle.Path, "demo", "PaymentsApi", "src", "Services", "PaymentProcessor.cs"));
        await handle.DisposeAsync();

        file.ShouldContain("await using var conn = await _dataSource.OpenConnectionAsync(ct);");
        Directory.Exists(handle.Path).ShouldBeFalse();
    }
}
