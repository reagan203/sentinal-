using Sentinel.Contracts;
using Sentinel.IntegrationTests.Sandbox;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-06 against the real Docker sandbox (PL-17). Skipped with a message when Docker is unavailable.</summary>
[Trait("Category", "Integration")]
public sealed class DockerSandboxRunnerContractTests : SandboxRunnerContract, IDisposable
{
    private readonly Docker.DotNet.IDockerClient _docker = SandboxTestEnvironment.CreateDockerClient();
    private SandboxTestEnvironment.Prepared? _env;

    protected override SandboxRequest GoodPatch => SandboxTestEnvironment.Request(_env!, _env!.GoodDiff);

    protected override SandboxRequest BadPatch => SandboxTestEnvironment.Request(_env!, _env!.WrongDiff);

    protected override async Task<ISandboxRunner> CreateSutAsync()
    {
        _env = await SandboxTestEnvironment.EnsureAsync();
        return SandboxTestEnvironment.CreateRunner(_env, _docker);
    }

    public void Dispose() => _docker.Dispose();
}
