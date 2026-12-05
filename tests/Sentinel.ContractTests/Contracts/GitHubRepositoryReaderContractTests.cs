using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.GitHub;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Contracts;

/// <summary>
/// CT-04 and CT-05 on the real GitHubRepositoryReader (PL-11, PL-T23) against a WireMock api.github.com that serves
/// the INC-1042 repository fixture in GitHub's response shapes. Runs in CI with no secrets.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class GitHubRepositoryReaderContractTests(PostgresFixture postgres) : RepositoryReaderContract, IDisposable
{
    private readonly FakeGitHubRepository _github = new();

    protected override string RepoId => Guid.Empty.ToString(); // not in Repositories: falls back to acme/payments

    protected override async Task<IRepositoryReader> CreateSutAsync() => _github.CreateReader(await postgres.CreateMigratedDatabaseAsync());

    public void Dispose() => _github.Dispose();
}

/// <summary>
/// CT-04 and CT-05 against the real demo repository on GitHub (PL-T23). Opt-in like CT-07's live test: skipped unless
/// SENTINEL_GITHUB_LIVE=1, SENTINEL_GITHUB_REPOSITORY and SENTINEL_GITHUB_APP_ID/_INSTALLATION_ID/_PRIVATE_KEY_PATH (or
/// SENTINEL_GITHUB_TOKEN) are set, so CI on forks never needs secrets. Needs PaymentsApi pushed with at least three commits on the default branch.
/// Run: dotnet test --project tests/Sentinel.ContractTests --filter-trait "Category=GitHubLive"
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "GitHubLive")]
public sealed class GitHubRepositoryReaderLiveContractTests(PostgresFixture postgres) : RepositoryReaderContract
{
    protected override string RepoId => Guid.Empty.ToString();

    protected override async Task<IRepositoryReader> CreateSutAsync()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var o = new GitHubOptions();
        GitHubOptions.Configure(o, configuration);
        if (configuration["SENTINEL_GITHUB_LIVE"] != "1" || !o.HasCredentials || o.Repository.Split('/').Length != 2)
        {
            Assert.Skip("Set SENTINEL_GITHUB_LIVE=1, SENTINEL_GITHUB_REPOSITORY and SENTINEL_GITHUB_APP_ID/_INSTALLATION_ID/_PRIVATE_KEY_PATH (or SENTINEL_GITHUB_TOKEN).");
        }

        var options = Options.Create(o);
        var http = new LiveHttpClientFactory();
        var api = new GitHubApiClient(http, new GitHubTokenProvider(options, http, new SystemClock()), options);
        return new GitHubRepositoryReader(api, PostgresFixture.CreateFactory(await postgres.CreateMigratedDatabaseAsync()), options);
    }

    private sealed class LiveHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromSeconds(30) };
    }
}
