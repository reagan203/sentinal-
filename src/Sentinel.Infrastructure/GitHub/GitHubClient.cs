using Sentinel.Domain;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.Infrastructure.GitHub;

/// <summary>
/// Sentinel:GitHub. The values come from environment variables (never appsettings in git):
/// SENTINEL_GITHUB_REPOSITORY (owner/name), SENTINEL_GITHUB_APP_ID, SENTINEL_GITHUB_INSTALLATION_ID,
/// SENTINEL_GITHUB_PRIVATE_KEY_PATH, or SENTINEL_GITHUB_TOKEN (a fine-grained token, for development without the App).
/// </summary>
public sealed class GitHubOptions
{
    public const string SectionName = "Sentinel:GitHub";

    /// <summary>REST base address. Tests point it at WireMock.</summary>
    public string ApiBaseUrl { get; set; } = "https://api.github.com/";

    /// <summary>Default repository as "owner/name", used when a Repositories row does not name one.</summary>
    public string Repository { get; set; } = string.Empty;

    /// <summary>Branch fix PRs target and workflows are dispatched on.</summary>
    public string BaseBranch { get; set; } = Domain.Entities.Repository.UsualBranch;

    public string AppId { get; set; } = string.Empty;

    public long? InstallationId { get; set; }

    public string PrivateKeyPath { get; set; } = string.Empty;

    /// <summary>A token instead of the App (development only). Wins over the App when set.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>How long DispatchWorkflowAsync looks for the run it started (GitHub answers 204 without a run id).</summary>
    public TimeSpan DispatchRunLookup { get; set; } = TimeSpan.FromSeconds(10);

    public bool HasCredentials => !string.IsNullOrWhiteSpace(Token)
        || (!string.IsNullOrWhiteSpace(AppId) && InstallationId is > 0 && !string.IsNullOrWhiteSpace(PrivateKeyPath));

    /// <summary>Binds the section, then lets the SENTINEL_GITHUB_* environment variables win.</summary>
    public static void Configure(GitHubOptions o, IConfiguration configuration)
    {
        configuration.GetSection(SectionName).Bind(o);
        o.Repository = configuration["SENTINEL_GITHUB_REPOSITORY"] is { Length: > 0 } repo ? repo : o.Repository;
        o.AppId = configuration["SENTINEL_GITHUB_APP_ID"] is { Length: > 0 } app ? app : o.AppId;
        o.PrivateKeyPath = configuration["SENTINEL_GITHUB_PRIVATE_KEY_PATH"] is { Length: > 0 } key ? key : o.PrivateKeyPath;
        o.Token = configuration["SENTINEL_GITHUB_TOKEN"] is { Length: > 0 } token ? token : o.Token;
        if (long.TryParse(configuration["SENTINEL_GITHUB_INSTALLATION_ID"], out var installation))
        {
            o.InstallationId = installation;
        }
    }
}

/// <summary>
/// Installation access tokens for the GitHub App (or the development token). Cached until 5 minutes before expiry.
/// Also the token source for the git workspace (PL-17), so a private repository clones with the same identity.
/// </summary>
public sealed class GitHubTokenProvider(IOptions<GitHubOptions> options, IHttpClientFactory httpFactory, IClock clock) : IGitAccessTokenSource
{
    public const string HttpClientName = "github-auth";

    /// <summary>A token is replaced this long before it expires, so none runs out in the middle of a job.</summary>
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Token, DateTimeOffset ExpiresAt)? _cached;

    public async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!string.IsNullOrWhiteSpace(o.Token))
        {
            return o.Token;
        }

        if (!o.HasCredentials)
        {
            return null;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_cached is { } c && c.ExpiresAt - RenewBefore > clock.UtcNow)
            {
                return c.Token;
            }

            using var rsa = RSA.Create();
            rsa.ImportFromPem(await File.ReadAllTextAsync(o.PrivateKeyPath, ct));
            var http = httpFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(o.ApiBaseUrl), $"app/installations/{o.InstallationId}/access_tokens"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AppJwt(o.AppId, rsa, clock.UtcNow));
            GitHubApiClient.AddStandardHeaders(request);
            using var response = await http.SendAsync(request, ct);
            await GitHubApiClient.EnsureSuccessAsync(response, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var token = doc.RootElement.GetProperty("token").GetString()!;
            var expires = doc.RootElement.TryGetProperty("expires_at", out var e) && e.TryGetDateTimeOffset(out var at) ? at : clock.UtcNow.AddMinutes(55);
            _cached = (token, expires);
            return token;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>GitHub App JWT: iat 60 s in the past (clock drift), exp 9 minutes ahead (max 10), iss = app id. RS256.</summary>
    public static string AppJwt(string appId, RSA rsa, DateTimeOffset now)
    {
        static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var payload = B64(JsonSerializer.SerializeToUtf8Bytes(new { iat = now.AddSeconds(-60).ToUnixTimeSeconds(), exp = now.AddMinutes(9).ToUnixTimeSeconds(), iss = appId }));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{B64(signature)}";
    }
}

/// <summary>A non-success answer from the GitHub REST API. The body is kept short and never contains the token.</summary>
public sealed class GitHubApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Thin REST client: JSON in and out, the standard headers, and the installation token per request.</summary>
public sealed class GitHubApiClient(IHttpClientFactory httpFactory, GitHubTokenProvider tokens, IOptions<GitHubOptions> options)
{
    public const string HttpClientName = "github";

    /// <summary>GitHub's error text, as far as it is logged and kept on a job.</summary>
    private const int MaxErrorLength = 300;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public Task<JsonElement> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    public Task<JsonElement> PostAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);

    public Task<JsonElement> PatchAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Patch, path, body, ct);

    /// <summary>GET that answers null for 404 instead of throwing.</summary>
    public async Task<JsonElement?> TryGetAsync(string path, CancellationToken ct)
    {
        try
        {
            return await GetAsync(path, ct);
        }
        catch (GitHubApiException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, accept: null, ct);
        var text = response.Content is null ? string.Empty : await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return doc.RootElement.Clone();
    }

    /// <summary>GET with a custom media type (e.g. application/vnd.github.diff), returned as text.</summary>
    public async Task<string> GetTextAsync(string path, string accept, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Get, path, null, accept, ct);
        return await response.Content.ReadAsStringAsync(ct);
    }

    /// <summary>Longest wait for a rate-limit reset before giving up (PL-11): a demo cannot sit out an hour.</summary>
    public static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromSeconds(10);

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, string? accept, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(new Uri(options.Value.ApiBaseUrl), path));
            AddStandardHeaders(request);
            if (accept is not null)
            {
                request.Headers.Accept.Clear();
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            }

            if (await tokens.GetTokenAsync(ct) is { } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body, options: Json);
            }

            var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (attempt == 0 && RateLimitWait(response, DateTimeOffset.UtcNow) is { } wait && wait <= MaxRateLimitWait)
            {
                response.Dispose();
                await Task.Delay(wait, ct);
                continue;
            }

            try
            {
                await EnsureSuccessAsync(response, ct);
            }
            catch
            {
                response.Dispose();
                throw;
            }

            return response;
        }
    }

    /// <summary>
    /// How long GitHub asks us to wait: Retry-After on 429 or a secondary-limit 403, or x-ratelimit-reset when the
    /// primary limit is spent (x-ratelimit-remaining: 0). Null when the response is not a rate-limit answer.
    /// </summary>
    public static TimeSpan? RateLimitWait(HttpResponseMessage response, DateTimeOffset now)
    {
        if (response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden))
        {
            return null;
        }

        if (response.Headers.RetryAfter is { } retry)
        {
            return retry.Delta ?? (retry.Date is { } date ? Max(date - now) : null);
        }

        if (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0"
            && response.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var epoch))
        {
            return Max(DateTimeOffset.FromUnixTimeSeconds(epoch) - now + TimeSpan.FromSeconds(1));
        }

        return response.StatusCode == HttpStatusCode.TooManyRequests ? TimeSpan.FromSeconds(1) : null;

        static TimeSpan Max(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }

    internal static void AddStandardHeaders(HttpRequestMessage request)
    {
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("sentinel", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    internal static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        var message = text;
        try
        {
            using var doc = JsonDocument.Parse(text);
            message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? text : text;
            if (doc.RootElement.TryGetProperty("errors", out var errors))
            {
                message += " " + errors.GetRawText();
            }
        }
        catch (JsonException)
        {
            // keep the raw text
        }

        throw new GitHubApiException(response.StatusCode,
            $"GitHub {(int)response.StatusCode} on {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}: {message.Truncate(MaxErrorLength)}");
    }
}
