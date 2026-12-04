using Microsoft.Extensions.Options;
using Sentinel.ContractTests.Contracts;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Fakes;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Persistence;

/// <summary>
/// CT-13 against the database-backed verifier the API and worker run while Sentinel:Adapters:Verifier = Fake (PL-16):
/// the deployment row is real, the window is measured from when it was reported. Dev 2's AI-12 verifier must pass the
/// same contract.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class SimulatedDeploymentVerifierContractTests(PostgresFixture postgres) : DeploymentVerifierContract
{
    private string? _connectionString;

    protected override async Task<IDeploymentVerifier> CreateSutAsync(ManualClock clock)
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        var options = new FixedOptionsMonitor<FakeVerifierOptions>(new FakeVerifierOptions { Result = VerificationResultKind.Failed, PendingSeconds = (int)Window.TotalSeconds });
        return new SimulatedDeploymentVerifier(PostgresFixture.CreateFactory(_connectionString), clock, options);
    }

    protected override async Task<Guid> CreateDeploymentAsync(DateTimeOffset at)
    {
        await using var db = PostgresFixture.CreateContext(_connectionString!);
        var project = new Project { Id = Guid.NewGuid(), Name = "Demo", CreatedAt = at };
        var service = new Service { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "payments-api", Language = "csharp", CreatedAt = at };
        var environment = new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = service.Id, Name = "staging", BaseUrl = "http://payments-staging:8080" };
        service.Environments.Add(environment);
        project.Services.Add(service);
        var deployment = new Deployment
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, EnvironmentId = environment.Id, Version = "1.4.3", CommitSha = "9c41e2d",
            ImageTag = "ghcr.io/acme/payments-api:1.4.3-9c41e2d", Type = DeploymentType.Fix, Status = DeploymentStatus.Succeeded,
            TriggeredBy = "github-actions#1", StartedAt = at, FinishedAt = at,
        };
        db.Projects.Add(project);
        db.Deployments.Add(deployment);
        await db.SaveChangesAsync();
        return deployment.Id;
    }

    [Fact]
    [Trait("Id", "CT-13")]
    public async Task Verify_UnknownDeployment_NotFound()
    {
        var sut = await CreateSutAsync(new ManualClock());
        await Should.ThrowAsync<NotFoundException>(() => sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None));
    }

    private sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
