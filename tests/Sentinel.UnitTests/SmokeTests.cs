namespace Sentinel.UnitTests;

public sealed class SmokeTests
{
    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Id", "SMOKE-1")]
    public void Solution_Builds_TestRunnerWorks() => true.ShouldBeTrue();
}
