using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-06. Failing tests are a result, never an exception.</summary>
[Trait("Category", "Contract")]
public abstract class SandboxRunnerContract
{
    protected abstract Task<ISandboxRunner> CreateSutAsync();

    protected abstract SandboxRequest GoodPatch { get; }

    protected abstract SandboxRequest BadPatch { get; }

    [Fact]
    [Trait("Id", "CT-06")]
    public async Task Run_GoodPatch_PassedWithLogsAndDuration()
    {
        var sut = await CreateSutAsync();

        var result = await sut.RunAsync(GoodPatch, CancellationToken.None);

        result.Outcome.ShouldBe(ValidationOutcome.Passed);
        result.Failed.ShouldBe(0);
        result.Passed.ShouldBeGreaterThan(0);
        result.Logs.ShouldNotBeNullOrWhiteSpace();
        result.DurationMs.ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    [Trait("Id", "CT-06")]
    public async Task Run_FailingTest_FailedResultNotException()
    {
        var sut = await CreateSutAsync();

        var result = await sut.RunAsync(BadPatch, CancellationToken.None);

        result.Outcome.ShouldBe(ValidationOutcome.Failed);
        result.Failed.ShouldBeGreaterThan(0);
        result.FailedTests.ShouldNotBeEmpty();
        result.Logs.ShouldNotBeNullOrWhiteSpace();
    }
}
