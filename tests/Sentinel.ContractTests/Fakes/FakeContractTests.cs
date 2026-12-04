using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.ContractTests.Contracts;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.ContractTests.Fakes;

public sealed class FixtureTelemetryQueryContractTests : TelemetryQueryContract
{
    private static readonly FixtureTelemetryQuery Sut = new(TestFixtures.IncidentDir);

    protected override Task<ITelemetryQuery> CreateSutAsync() => Task.FromResult<ITelemetryQuery>(Sut);

    protected override (DateTimeOffset From, DateTimeOffset To) FixtureWindow => Sut.Coverage;
}

public sealed class SnapshotRepositoryReaderContractTests : RepositoryReaderContract
{
    protected override Task<IRepositoryReader> CreateSutAsync() =>
        Task.FromResult<IRepositoryReader>(new SnapshotRepositoryReader(TestFixtures.IncidentDir));

    protected override string RepoId => "fixture";
}

public sealed class ScriptedSandboxRunnerContractTests : SandboxRunnerContract
{
    protected override Task<ISandboxRunner> CreateSutAsync() =>
        Task.FromResult<ISandboxRunner>(new ScriptedSandboxRunner(Options.Create(new ScriptedSandboxOptions { Delay = TimeSpan.Zero })));

    protected override SandboxRequest GoodPatch =>
        new("fixture", "9c41e2d", File.ReadAllText(Path.Combine(TestFixtures.IncidentDir, "repo", "expected-fix.diff")), null, TimeSpan.FromSeconds(180));

    protected override SandboxRequest BadPatch => new("fixture", "9c41e2d", "diff --git a/x b/x\n+// no fix", null, TimeSpan.FromSeconds(180));
}

public sealed class SimulatedPipelineGatewayContractTests : PipelineGatewayContract
{
    private readonly ManualClock _clock = new();
    private SimulatedPipelineGateway? _sut;

    protected override Task<IPipelineGateway> CreateSutAsync()
    {
        _sut = new SimulatedPipelineGateway(_clock, Options.Create(new SimulatedPipelineOptions()));
        return Task.FromResult<IPipelineGateway>(_sut);
    }

    protected override Task AdvanceAsync()
    {
        _clock.Advance(TimeSpan.FromSeconds(4));
        return Task.CompletedTask;
    }

    protected override Task<long> LatestRunIdAsync() => Task.FromResult(_sut!.RunIds.Max());
}

public sealed class InMemoryIncidentStoreContractTests : IncidentStoreContract
{
    protected override Task<IIncidentStore> CreateSutAsync() => Task.FromResult<IIncidentStore>(new InMemoryIncidentStore());
}

public sealed class RecordingEventPublisherContractTests : EventPublisherContract
{
    protected override Task<IEventPublisher> CreateSutAsync() => Task.FromResult<IEventPublisher>(new RecordingEventPublisher());
}

public sealed class ConfigurableVerifierContractTests : DeploymentVerifierContract
{
    private ConfigurableVerifier? _sut;

    protected override Task<IDeploymentVerifier> CreateSutAsync(ManualClock clock)
    {
        _sut = new ConfigurableVerifier(clock);
        return Task.FromResult<IDeploymentVerifier>(_sut);
    }

    protected override Task<Guid> CreateDeploymentAsync(DateTimeOffset at)
    {
        var id = Guid.NewGuid();
        _sut!.RegisterDeployment(id, at);
        return Task.FromResult(id);
    }
}
