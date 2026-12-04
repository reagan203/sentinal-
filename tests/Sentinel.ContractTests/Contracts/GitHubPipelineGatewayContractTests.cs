using Sentinel.Contracts;
using Sentinel.IntegrationTests.GitHub;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Contracts;

/// <summary>
/// CT-07 against the real GitHubPipelineGateway (PL-14) on a stateful fake of api.github.com (WireMock.Net) and a real
/// Postgres for the idempotency keys. Opening a PR triggers a payments-ci run, as on GitHub; AdvanceAsync moves it on.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class GitHubPipelineGatewayContractTests(PostgresFixture postgres) : PipelineGatewayContract, IDisposable
{
    private readonly FakeGitHub _github = new();

    protected override async Task<IPipelineGateway> CreateSutAsync() => _github.CreateGateway(await postgres.CreateMigratedDatabaseAsync());

    protected override Task AdvanceAsync()
    {
        _github.Advance();
        return Task.CompletedTask;
    }

    protected override Task<long> LatestRunIdAsync() => Task.FromResult(_github.RunIds.Max());

    public void Dispose() => _github.Dispose();
}
