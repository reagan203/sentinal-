#:property PublishAot=false
// Points the GitHub App's webhook at a new URL (PL-15): PATCH https://api.github.com/app/hook/config, authenticated
// with an app JWT (RS256, signed with the App's private key). Use it when the cloudflared quick-tunnel URL changes,
// so nobody clicks through GitHub settings on stage. A .NET 10 file-based app: run it with scripts/set-webhook-url.ps1.
//
//   dotnet run scripts/tools/SetWebhookUrl.cs -- https://<tunnel>/api/v1/webhooks/github [--dry-run]
//
// Env: SENTINEL_GITHUB_APP_ID, SENTINEL_GITHUB_PRIVATE_KEY_PATH. Optional SENTINEL_GITHUB_WEBHOOK_SECRET also
// rotates the secret on GitHub's side (it must match the API's). --dry-run prints the request without sending it.
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var url = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
var dryRun = args.Contains("--dry-run");
if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
{
    Console.Error.WriteLine("usage: SetWebhookUrl.cs https://<host>/api/v1/webhooks/github [--dry-run]");
    return 2;
}

var appId = Environment.GetEnvironmentVariable("SENTINEL_GITHUB_APP_ID");
var keyPath = Environment.GetEnvironmentVariable("SENTINEL_GITHUB_PRIVATE_KEY_PATH");
if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(keyPath) || !File.Exists(keyPath))
{
    Console.Error.WriteLine("Set SENTINEL_GITHUB_APP_ID and SENTINEL_GITHUB_PRIVATE_KEY_PATH (the App's .pem). See docs/handover/manual-steps.md section 7.");
    return 2;
}

using var rsa = RSA.Create();
rsa.ImportFromPem(File.ReadAllText(keyPath));
var jwt = AppJwt(appId, rsa, DateTimeOffset.UtcNow);

var config = new Dictionary<string, string> { ["url"] = url, ["content_type"] = "json", ["insecure_ssl"] = "0" };
var secret = Environment.GetEnvironmentVariable("SENTINEL_GITHUB_WEBHOOK_SECRET");
if (!string.IsNullOrEmpty(secret))
{
    config["secret"] = secret;
}

var body = JsonSerializer.Serialize(config);
if (dryRun)
{
    Console.WriteLine($"PATCH https://api.github.com/app/hook/config (app {appId}, JWT {jwt.Length} chars)");
    Console.WriteLine(body.Replace(secret ?? "\u0000", "***"));
    return 0;
}

using var http = new HttpClient { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(20) };
http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("sentinel-tools", "1.0"));
http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);

using var response = await http.PatchAsync("app/hook/config", new StringContent(body, Encoding.UTF8, "application/json"));
var text = await response.Content.ReadAsStringAsync();
if (!response.IsSuccessStatusCode)
{
    Console.Error.WriteLine($"GitHub answered {(int)response.StatusCode}: {text}");
    return 1;
}

using var doc = JsonDocument.Parse(text);
Console.WriteLine($"Webhook URL is now {doc.RootElement.GetProperty("url").GetString()}");
return 0;

// GitHub App JWT: iat 60 s in the past (clock drift), exp 9 minutes ahead (max 10), iss = app id.
static string AppJwt(string appId, RSA rsa, DateTimeOffset now)
{
    static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
    var payload = B64(JsonSerializer.SerializeToUtf8Bytes(new
    {
        iat = now.AddSeconds(-60).ToUnixTimeSeconds(),
        exp = now.AddMinutes(9).ToUnixTimeSeconds(),
        iss = appId,
    }));
    var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    return $"{header}.{payload}.{B64(signature)}";
}
