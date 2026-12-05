using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.GitHub;

/// <summary>PL-11: the App token lifecycle (PL-T22) and the real IRepositoryReader on a WireMock GitHub.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class GitHubRepositoryReaderTests(PostgresFixture postgres) : IDisposable
{
    private const string AppId = "1234567";
    private const string KnownFile = "demo/PaymentsApi/src/Services/PaymentProcessor.cs";
    private readonly FakeGitHubRepository _github = new();
    private readonly string _keyDir = Directory.CreateTempSubdirectory("sentinel-app-key-").FullName;

    [Fact]
    [Trait("Id", "PL-T22")]
    public async Task InstallationToken_ManyCalls_OneExchange_RefreshedFiveMinutesBeforeExpiry()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock();
        _github.TokenExpiresAt = clock.UtcNow.AddHours(1);
        using var rsa = RSA.Create(2048);
        var sut = _github.CreateReader(await postgres.CreateMigratedDatabaseAsync(), AppOptions(rsa), clock);

        for (var i = 0; i < 5; i++)
        {
            (await sut.GetFileAsync("any", KnownFile, null, ct)).ShouldNotBeNull();
        }

        _github.AppJwts.Count.ShouldBe(1);

        // Six minutes before expiry the cached token is still used.
        clock.Set(_github.TokenExpiresAt.AddMinutes(-6));
        await sut.GetRecentCommitsAsync("any", 1, ct);
        _github.AppJwts.Count.ShouldBe(1);

        // Four minutes before expiry (inside the 5 minute margin) a new token is requested.
        clock.Set(_github.TokenExpiresAt.AddMinutes(-4));
        _github.TokenExpiresAt = clock.UtcNow.AddHours(1);
        await sut.GetRecentCommitsAsync("any", 1, ct);
        _github.AppJwts.Count.ShouldBe(2);

        // The JWT: RS256 over header.payload with the App's key; iss = app id, iat 60 s back, exp 9 minutes ahead.
        var jwt = _github.AppJwts.Last().Split('.');
        using var header = JsonDocument.Parse(Base64Url(jwt[0]));
        header.RootElement.GetProperty("alg").GetString().ShouldBe("RS256");
        using var payload = JsonDocument.Parse(Base64Url(jwt[1]));
        payload.RootElement.GetProperty("iss").GetString().ShouldBe(AppId);
        payload.RootElement.GetProperty("iat").GetInt64().ShouldBe(clock.UtcNow.AddSeconds(-60).ToUnixTimeSeconds());
        payload.RootElement.GetProperty("exp").GetInt64().ShouldBe(clock.UtcNow.AddMinutes(9).ToUnixTimeSeconds());
        rsa.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), Base64Url(jwt[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).ShouldBeTrue();

        // Every API call carried the installation token, never the JWT.
        _github.Calls.Where(c => c.Call.StartsWith("GET ", StringComparison.Ordinal))
            .ShouldAllBe(c => c.Authorization == $"Bearer {FakeGitHubRepository.InstallationToken}");
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public async Task GetFile_RepositoryRow_UsesItsOwnerNameAndDefaultBranch()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var repoId = await AddRepositoryAsync(cs, FakeGitHubRepository.Owner, FakeGitHubRepository.Repo, "release");
        var sut = _github.CreateReader(cs, _github.TokenOptions("someone/else"));

        var file = await sut.GetFileAsync(repoId.ToString(), KnownFile, null, ct);

        file.ShouldNotBeNull();
        file.BlobSha.ShouldBe(FakeGitHubRepository.GitBlobSha(file.Content));
        _github.Calls.ShouldContain(c => c.Call == $"GET /repos/acme/payments/contents/{KnownFile}");
        _github.Server.LogEntries.ShouldContain(e => e.RequestMessage!.Path.EndsWith(KnownFile, StringComparison.Ordinal)
            && e.RequestMessage.Query!["ref"].Single() == "release");
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public async Task GetFile_LargeFileDirectoryAndTraversal_BlobApiOrNull()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = _github.CreateReader(await postgres.CreateMigratedDatabaseAsync());
        _github.LargeFiles.Add(KnownFile);

        var large = await sut.GetFileAsync("any", KnownFile, "v1.4.2", ct);
        large.ShouldNotBeNull().Content.ShouldContain("ProcessPaymentAsync");
        _github.Count("GET", "/repos/acme/payments/git/blobs/").ShouldBe(1);

        (await sut.GetFileAsync("any", "demo/PaymentsApi/src", null, ct)).ShouldBeNull();
        (await sut.GetFileAsync("any", "../../etc/passwd", null, ct)).ShouldBeNull();
        _github.Calls.ShouldNotContain(c => c.Call.Contains("passwd", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public async Task GetRecentCommits_CountOverCap_AskedFor30_RateLimitRetriedOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = _github.CreateReader(await postgres.CreateMigratedDatabaseAsync());
        _github.RateLimitOnce("/repos/acme/payments/commits");

        var commits = await sut.GetRecentCommitsAsync("any", 500, ct);

        commits.Count.ShouldBe(3); // the fixture has three
        commits.Select(c => c.CommittedAt).ShouldBeInOrder(SortDirection.Descending);
        _github.Server.LogEntries.ShouldContain(e => e.RequestMessage!.Path == "/repos/acme/payments/commits"
            && e.RequestMessage.Query!["per_page"].Single() == "30");
        _github.Count("GET", "/repos/acme/payments/commits").ShouldBe(1 + 1 + 3); // limited, retried, three details
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public async Task GetCommitDiff_AsksForDiffMediaType_RejectsNonHexSha()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = _github.CreateReader(await postgres.CreateMigratedDatabaseAsync());

        var diff = await sut.GetCommitDiffAsync("any", "9c41e2d", ct);

        diff.ShouldStartWith("diff --git");
        _github.Calls.ShouldContain(c => c.Call == "GET /repos/acme/payments/commits/9c41e2d" && c.Accept == "application/vnd.github.diff");
        await Should.ThrowAsync<ArgumentException>(() => sut.GetCommitDiffAsync("any", "../pulls", ct));
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public void RateLimitWait_Headers_RetryAfterOrResetOrNone()
    {
        var now = new DateTimeOffset(2026, 12, 5, 6, 0, 0, TimeSpan.Zero);
        using var retryAfter = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        retryAfter.Headers.RetryAfter = new(TimeSpan.FromSeconds(3));
        GitHubApiClient.RateLimitWait(retryAfter, now).ShouldBe(TimeSpan.FromSeconds(3));

        using var spent = new HttpResponseMessage(HttpStatusCode.Forbidden);
        spent.Headers.Add("x-ratelimit-remaining", "0");
        spent.Headers.Add("x-ratelimit-reset", now.AddSeconds(5).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        GitHubApiClient.RateLimitWait(spent, now).ShouldBe(TimeSpan.FromSeconds(6));

        using var forbidden = new HttpResponseMessage(HttpStatusCode.Forbidden);
        GitHubApiClient.RateLimitWait(forbidden, now).ShouldBeNull(); // a permission problem, not a rate limit
        using var ok = new HttpResponseMessage(HttpStatusCode.OK);
        GitHubApiClient.RateLimitWait(ok, now).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "PL-T23")]
    public async Task ConnectRepository_RepositoryReal_VerifiesInstallationCanReadIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Repository"] = "Real",
            ["Sentinel:GitHub:ApiBaseUrl"] = _github.BaseUrl,
            ["SENTINEL_GITHUB_TOKEN"] = FakeGitHubRepository.InstallationToken,
        });
        using var http = api.CreateClientAs(UserRole.Approver);
        using var created = await http.PostAsJsonAsync("/api/v1/projects", new { name = "Payments" }, ct);
        var projectId = (await created.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();

        using var ok = await http.PostAsJsonAsync($"/api/v1/projects/{projectId}/repositories", new { owner = "acme", name = "payments" }, ct);
        ok.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var denied = await http.PostAsJsonAsync($"/api/v1/projects/{projectId}/repositories", new { owner = "acme", name = "secret" }, ct);
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        denied.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await denied.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("acme/secret");
    }

    public void Dispose()
    {
        _github.Dispose();
        Directory.Delete(_keyDir, recursive: true);
    }

    private IOptions<GitHubOptions> AppOptions(RSA rsa)
    {
        var keyPath = Path.Combine(_keyDir, "app.pem");
        File.WriteAllText(keyPath, rsa.ExportRSAPrivateKeyPem());
        return Options.Create(new GitHubOptions
        {
            ApiBaseUrl = _github.BaseUrl, Repository = $"{FakeGitHubRepository.Owner}/{FakeGitHubRepository.Repo}",
            AppId = AppId, InstallationId = FakeGitHubRepository.InstallationId, PrivateKeyPath = keyPath,
        });
    }

    private static async Task<Guid> AddRepositoryAsync(string cs, string owner, string name, string branch)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        var project = new Project { Id = Guid.NewGuid(), Name = "p" };
        db.Projects.Add(project);
        var repo = new Repository { Id = Guid.NewGuid(), ProjectId = project.Id, Owner = owner, Name = name, DefaultBranch = branch };
        db.Repositories.Add(repo);
        await db.SaveChangesAsync();
        return repo.Id;
    }

    private static byte[] Base64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + ((4 - (b.Length % 4)) % 4), '='));
    }
}
