using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-13: Pending until the post-deploy window has elapsed (ManualClock).</summary>
[Trait("Category", "Contract")]
public abstract class DeploymentVerifierContract
{
    protected abstract Task<IDeploymentVerifier> CreateSutAsync(ManualClock clock);

    /// <summary>Records a deployment that finished at <paramref name="at"/>; returns its id.</summary>
    protected abstract Task<Guid> CreateDeploymentAsync(DateTimeOffset at);

    /// <summary>Post-deploy window the implementation uses (60 s, deep-end S8).</summary>
    protected virtual TimeSpan Window => TimeSpan.FromSeconds(60);

    [Fact]
    [Trait("Id", "CT-13")]
    public async Task Verify_BeforeWindowElapsed_Pending_ThenVerdict()
    {
        var clock = new ManualClock();
        var sut = await CreateSutAsync(clock);
        var id = await CreateDeploymentAsync(clock.UtcNow);

        (await sut.VerifyAsync(id, CancellationToken.None)).Result.ShouldBe(VerificationResultKind.Pending);
        clock.Advance(Window - TimeSpan.FromSeconds(1));
        (await sut.VerifyAsync(id, CancellationToken.None)).Result.ShouldBe(VerificationResultKind.Pending);
        clock.Advance(TimeSpan.FromSeconds(2));
        (await sut.VerifyAsync(id, CancellationToken.None)).Result.ShouldNotBe(VerificationResultKind.Pending);
    }
}
