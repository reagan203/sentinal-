using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.Persistence;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Types;
using WireMock.Util;

namespace Sentinel.IntegrationTests.GitHub;

/// <summary>
/// Read side of api.github.com for PL-11 on WireMock.Net: the App token exchange, repos/{o}/{r}, contents, blobs,
/// commits (list, detail, diff). Content is the INC-1042 fixture (fixtures/inc-1042/repo: PaymentsApi at v1.4.2 plus
/// three commits) served in GitHub's response shapes, so CT-04/CT-05 run on the real reader without the App.
/// When the demo repository is live, GitHubLive tests cover the same contract against GitHub itself.
/// </summary>
public sealed class FakeGitHubRepository : IDisposable
{
    public const string Owner = "acme";
    public const string Repo = "payments";
    public const string InstallationToken = "ghs_fake-installation-token-for-reader";
    public const long InstallationId = 4242;

    private readonly Dictionary<string, string> _files;
    private readonly List<JsonObject> _commits;
    private readonly ConcurrentDictionary<string, int> _rateLimitOnce = new(StringComparer.Ordinal);

    public FakeGitHubRepository(string? incidentFixtureDir = null)
    {
        var dir = Path.Combine(incidentFixtureDir ?? FixturePaths.Incident(new FixtureOptions()), "repo");
        var filesDir = Path.Combine(dir, "files");
        _files = Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(filesDir, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
        _commits = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "commits.json")))!.AsArray().Select(n => n!.AsObject()).ToList();

        Server = WireMockServer.Start();
        Server.Given(Request.Create().UsingAnyMethod().WithPath(new WireMock.Matchers.RegexMatcher(".*")))
            .RespondWith(Response.Create().WithCallback(Handle));
    }

    public WireMockServer Server { get; }

    public string BaseUrl => Server.Url! + "/";

    /// <summary>What the token endpoint answers as expires_at. Tests move it with their ManualClock.</summary>
    public DateTimeOffset TokenExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(1);

    /// <summary>Paths that answer as GitHub does for files over 1 MB: encoding "none", no content.</summary>
    public HashSet<string> LargeFiles { get; } = new(StringComparer.Ordinal);

    /// <summary>"GET /repos/acme/payments/commits" and so on, with the Authorization and Accept headers.</summary>
    public ConcurrentQueue<(string Call, string? Authorization, string? Accept)> Calls { get; } = new();

    /// <summary>App JWTs presented to the token endpoint.</summary>
    public ConcurrentQueue<string> AppJwts { get; } = new();

    public int Count(string method, string pathPrefix) => Calls.Count(c => c.Call.StartsWith($"{method} {pathPrefix}", StringComparison.Ordinal));

    /// <summary>The next request whose path starts with <paramref name="pathPrefix"/> gets a 429 with Retry-After: 1.</summary>
    public void RateLimitOnce(string pathPrefix) => _rateLimitOnce[pathPrefix] = 1;

    /// <summary>Reader options with the development token (no App).</summary>
    public IOptions<GitHubOptions> TokenOptions(string repository = $"{Owner}/{Repo}") =>
        Options.Create(new GitHubOptions { ApiBaseUrl = BaseUrl, Repository = repository, Token = InstallationToken });

    /// <summary>A reader on this fake; repoIds not in the database fall back to acme/payments.</summary>
    public GitHubRepositoryReader CreateReader(string connectionString, IOptions<GitHubOptions>? options = null, IClock? clock = null)
    {
        var o = options ?? TokenOptions();
        var http = new PlainHttpClientFactory();
        var tokens = new GitHubTokenProvider(o, http, clock ?? new SystemClock());
        return new GitHubRepositoryReader(new GitHubApiClient(http, tokens, o), PostgresFixture.CreateFactory(connectionString), o);
    }

    public void Dispose() => Server.Stop();

    public static string GitBlobSha(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
#pragma warning disable CA5350 // git object ids are SHA-1 by definition
        return Convert.ToHexStringLower(SHA1.HashData([.. header, .. bytes]));
#pragma warning restore CA5350
    }

    private IResponseMessage Handle(IRequestMessage request)
    {
        var path = request.Path;
        var method = request.Method.ToUpperInvariant();
        var auth = Header(request, "Authorization");
        var accept = Header(request, "Accept");
        Calls.Enqueue(($"{method} {path}", auth, accept));

        foreach (var prefix in _rateLimitOnce.Keys)
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal) && _rateLimitOnce.TryRemove(prefix, out _))
            {
                var limited = Text(429, """{"message":"You have exceeded a secondary rate limit."}""", "application/json; charset=utf-8");
                limited.AddHeader("Retry-After", "1");
                return limited;
            }
        }

        if (method == "POST" && path == $"/app/installations/{InstallationId}/access_tokens")
        {
            if (auth is not { } bearer || !bearer.StartsWith("Bearer ", StringComparison.Ordinal) || bearer.Count(c => c == '.') != 2)
            {
                return Json(401, new JsonObject { ["message"] = "A JSON web token could not be decoded" });
            }

            AppJwts.Enqueue(bearer["Bearer ".Length..]);
            return Json(201, new JsonObject { ["token"] = InstallationToken, ["expires_at"] = TokenExpiresAt.ToString("yyyy-MM-ddTHH:mm:ssZ") });
        }

        if (auth != $"Bearer {InstallationToken}")
        {
            return Json(401, new JsonObject { ["message"] = "Bad credentials" });
        }

        var repoPrefix = $"/repos/{Owner}/{Repo}";
        if (path == repoPrefix)
        {
            return Json(200, new JsonObject { ["full_name"] = $"{Owner}/{Repo}", ["default_branch"] = "main", ["private"] = false });
        }

        if (!path.StartsWith(repoPrefix + "/", StringComparison.Ordinal))
        {
            return Json(404, new JsonObject { ["message"] = "Not Found" });
        }

        var rest = path[(repoPrefix.Length + 1)..];
        if (rest.StartsWith("contents/", StringComparison.Ordinal))
        {
            var file = Uri.UnescapeDataString(rest["contents/".Length..]);
            if (_files.TryGetValue(file, out var content))
            {
                var large = LargeFiles.Contains(file);
                return Json(200, new JsonObject
                {
                    ["type"] = "file", ["path"] = file, ["sha"] = GitBlobSha(content), ["size"] = Encoding.UTF8.GetByteCount(content),
                    ["encoding"] = large ? "none" : "base64", ["content"] = large ? "" : Base64Lines(content),
                });
            }

            var prefix = file.TrimEnd('/') + "/";
            if (_files.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            {
                return Json(200, new JsonArray(new JsonObject { ["type"] = "dir", ["path"] = file }));
            }

            return Json(404, new JsonObject { ["message"] = "Not Found" });
        }

        if (rest.StartsWith("git/blobs/", StringComparison.Ordinal))
        {
            var sha = rest["git/blobs/".Length..];
            var match = _files.Values.FirstOrDefault(c => GitBlobSha(c) == sha);
            return match is null
                ? Json(404, new JsonObject { ["message"] = "Not Found" })
                : Json(200, new JsonObject { ["sha"] = sha, ["encoding"] = "base64", ["content"] = Base64Lines(match) });
        }

        if (rest == "commits")
        {
            var perPage = request.Query?.TryGetValue("per_page", out var pp) == true && int.TryParse(pp.FirstOrDefault(), out var n) ? n : 30;
            var list = new JsonArray(_commits
                .OrderByDescending(c => DateTimeOffset.Parse(c["committedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture))
                .Take(perPage)
                .Select(c => (JsonNode)new JsonObject { ["sha"] = c["sha"]!.GetValue<string>() })
                .ToArray());
            return Json(200, list);
        }

        if (rest.StartsWith("commits/", StringComparison.Ordinal))
        {
            var sha = rest["commits/".Length..];
            var commit = _commits.FirstOrDefault(c => c["sha"]!.GetValue<string>().StartsWith(sha, StringComparison.OrdinalIgnoreCase));
            if (commit is null)
            {
                return Json(422, new JsonObject { ["message"] = $"No commit found for SHA: {sha}" });
            }

            if (accept?.Contains("application/vnd.github.diff", StringComparison.Ordinal) == true)
            {
                return Text(200, commit["diff"]!.GetValue<string>(), "application/vnd.github.diff; charset=utf-8");
            }

            var when = commit["committedAt"]!.GetValue<string>();
            var person = new JsonObject { ["name"] = commit["author"]!.GetValue<string>(), ["email"] = "dev@example.test", ["date"] = when };
            return Json(200, new JsonObject
            {
                ["sha"] = commit["sha"]!.GetValue<string>(),
                ["commit"] = new JsonObject { ["message"] = commit["message"]!.GetValue<string>(), ["author"] = person, ["committer"] = person.DeepClone() },
                ["files"] = new JsonArray(commit["changedFiles"]!.AsArray().Select(f => (JsonNode)new JsonObject { ["filename"] = f!.GetValue<string>(), ["status"] = "modified" }).ToArray()),
            });
        }

        return Json(404, new JsonObject { ["message"] = "Not Found" });
    }

    private static string? Header(IRequestMessage request, string name) =>
        request.Headers?.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();

    /// <summary>GitHub wraps base64 content at 60 characters with \n.</summary>
    private static string Base64Lines(string content) =>
        string.Join('\n', Convert.ToBase64String(Encoding.UTF8.GetBytes(content)).Chunk(60).Select(c => new string(c))) + "\n";

    private static ResponseMessage Json(int status, JsonNode body) => Text(status, body.ToJsonString(), "application/json; charset=utf-8");

    private static ResponseMessage Text(int status, string body, string contentType)
    {
        var message = new ResponseMessage
        {
            StatusCode = status,
            BodyData = new BodyData { BodyAsString = body, DetectedBodyType = BodyType.String, Encoding = Encoding.UTF8 },
        };
        message.AddHeader("Content-Type", contentType);
        return message;
    }

    private sealed class PlainHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromSeconds(30) };
    }
}
