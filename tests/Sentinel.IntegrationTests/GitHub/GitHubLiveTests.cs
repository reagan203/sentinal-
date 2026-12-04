using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.GitHub;

/// <summary>
/// CT-07 against real GitHub (PL-14): opens a PR on a throwaway sentinel/fix-LIVE-* branch, checks it, then closes it
/// and deletes the branch. Opt-in: set SENTINEL_GITHUB_LIVE=1 plus SENTINEL_GITHUB_REPOSITORY and the App credentials
/// (or SENTINEL_GITHUB_TOKEN). Run: dotnet test --project tests/Sentinel.IntegrationTests --filter-trait "Category=GitHubLive"
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "GitHubLive")]
public sealed class GitHubLiveTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Id", "CT-07")]
    public async Task OpenPullRequest_RealRepository_OpensIdempotentlyThenCleansUp()
    {
        var ct = TestContext.Current.CancellationToken;
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var o = new GitHubOptions();
        GitHubOptions.Configure(o, configuration);
        if (configuration["SENTINEL_GITHUB_LIVE"] != "1" || !o.HasCredentials || o.Repository.Split('/').Length != 2)
        {
            Assert.Skip("Set SENTINEL_GITHUB_LIVE=1, SENTINEL_GITHUB_REPOSITORY and the GitHub App credentials to run the live test.");
        }

        var options = Options.Create(o);
        var clock = new SystemClock();
        var http = new LiveHttpClientFactory();
        var api = new GitHubApiClient(http, new GitHubTokenProvider(options, http, clock), options);
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var sut = new GitHubPipelineGateway(api, new StubWorkspace(), new IdempotencyStore(factory, clock), factory, options, clock,
            NullLogger<GitHubPipelineGateway>.Instance);
        var key = $"LIVE-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
        var branch = $"{GitHubPipelineGateway.FixBranchPrefix}{key}";
        var baseSha = (await api.GetAsync($"repos/{o.Repository}/commits/{o.BaseBranch}", ct)).GetProperty("sha").GetString()!;
        var diff = $"""
            diff --git a/demo/PaymentsApi/tests/sentinel-live-check.txt b/demo/PaymentsApi/tests/sentinel-live-check.txt
            new file mode 100644
            --- /dev/null
            +++ b/demo/PaymentsApi/tests/sentinel-live-check.txt
            @@ -0,0 +1 @@
            +{key}
            """;
        var request = new OpenPrRequest("live", key, branch, PullRequestBody.Title(key, "live gateway check (closed automatically)"),
            "Sentinel CT-07 live check. Closed by the test.\n\n" + PullRequestBody.Marker(Guid.Empty), PullRequestBody.Labels(key), diff, baseSha);

        PullRequestInfo? pr = null;
        try
        {
            pr = await sut.OpenPullRequestAsync(request, ct);
            var again = await sut.OpenPullRequestAsync(request, ct);

            again.ShouldBe(pr);
            pr.Url.ShouldStartWith($"https://github.com/{o.Repository}/pull/");
            var live = await api.GetAsync($"repos/{o.Repository}/pulls/{pr.Number}", ct);
            live.GetProperty("head").GetProperty("ref").GetString().ShouldBe(branch);
        }
        finally
        {
            if (pr is not null)
            {
                await api.PatchAsync($"repos/{o.Repository}/pulls/{pr.Number}", new { state = "closed" }, ct);
            }

            try
            {
                await api.SendAsync(HttpMethod.Delete, $"repos/{o.Repository}/git/refs/heads/{branch}", null, ct);
            }
            catch (GitHubApiException)
            {
                // the branch was never created
            }

            try
            {
                await api.SendAsync(HttpMethod.Delete, $"repos/{o.Repository}/labels/{Uri.EscapeDataString($"incident:{key}")}", null, ct);
            }
            catch (GitHubApiException)
            {
                // the label was never created
            }
        }
    }

    private sealed class LiveHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromSeconds(30) };
    }
}
