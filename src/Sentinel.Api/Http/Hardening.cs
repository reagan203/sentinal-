using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using Sentinel.Api.Controllers;
using Sentinel.Api.Webhooks;

namespace Sentinel.Api.Http;

/// <summary>Sentinel:Security. CORS origins for the web app (plus SENTINEL_CORS_ORIGINS, comma-separated, e.g. a tunnel).</summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Sentinel:Security";

    public string[] CorsOrigins { get; set; } = ["http://localhost:5173"];

    public string[] TrustedProxies { get; set; } = [];
}

/// <summary>
/// PL-19 request budgets and rate limits (NFR-S1..S3, SRS 12). Numbers live here so docs/security.md can point at
/// one place.
/// </summary>
public static class Hardening
{
    public const string CorsPolicy = "sentinel-web";

    /// <summary>The window every "per minute" limit below counts in.</summary>
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

    /// <summary>Login attempts per client IP per minute (PL-T41).</summary>
    public const int LoginPerMinute = 30;

    /// <summary>New accounts per client IP per minute (PL-22): each one costs a password hash and a row.</summary>
    public const int RegistrationsPerMinute = 10;

    /// <summary>Signed webhook deliveries per client IP per minute. GitHub bursts: one cd run sends 20+ events.</summary>
    public const int WebhookPerMinute = 600;

    /// <summary>Deliveries that FAIL the HMAC check, per client IP per minute (PL-T41, checked after the signature).</summary>
    public const int WebhookBadSignaturePerMinute = 30;

    /// <summary>Default request body cap. Ingest (8 MB) and webhooks (2 MB) raise it per controller.</summary>
    public const long MaxRequestBodyBytes = 1024 * 1024;

    /// <summary>SignalR: clients only send small invocations (join/leave a group).</summary>
    public const long MaxHubMessageBytes = 32 * 1024;

    public static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    public static WebApplicationBuilder AddSentinelHardening(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxRequestBodyBytes);
        var trustedProxies = builder.Configuration.GetSection($"{SecurityOptions.SectionName}:{nameof(SecurityOptions.TrustedProxies)}").Get<string[]>() ?? [];
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            foreach (var proxy in trustedProxies)
            {
                o.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            }
        });

        builder.Services.AddOptions<SecurityOptions>()
            .Bind(builder.Configuration.GetSection(SecurityOptions.SectionName))
            .PostConfigure(o =>
            {
                var extra = builder.Configuration["SENTINEL_CORS_ORIGINS"];
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    o.CorsOrigins = [.. o.CorsOrigins, .. extra.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                }
            })
            .Validate(o => o.CorsOrigins.All(x => Uri.TryCreate(x, UriKind.Absolute, out var u) && u.AbsolutePath == "/"),
                "Sentinel:Security:CorsOrigins must be origins such as http://localhost:5173 (no path).")
            .ValidateOnStart();

        builder.Services.AddCors(o => o.AddPolicy(CorsPolicy, _ => { }));
        builder.Services.AddSingleton<Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyProvider, ConfiguredCorsPolicyProvider>();

        builder.Services.AddSingleton<WebhookFailureLimiter>();
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AuthController.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ClientKey(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = LoginPerMinute, Window = Hardening.RateWindow }));
            o.AddPolicy(AuthController.RegisterRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ClientKey(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = RegistrationsPerMinute, Window = Hardening.RateWindow }));
            o.AddPolicy(GitHubWebhookController.RateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ClientKey(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = WebhookPerMinute, Window = Hardening.RateWindow }));
            o.OnRejected = async (ctx, ct) =>
            {
                var retryAfter = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : Hardening.RateWindow;
                await WriteTooManyRequestsAsync(ctx.HttpContext, retryAfter);
            };
        });
        return builder;
    }

    /// <summary>429 problem+json with Retry-After in whole seconds (at least 1).</summary>
    public static async Task WriteTooManyRequestsAsync(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = 429, Title = "Too Many Requests", Detail = $"Too many requests; try again in {seconds} s." },
        });
    }

    /// <summary>nosniff, no framing, no referrer: the API serves JSON only (Scalar in Development aside).</summary>
    public static IApplicationBuilder UseSentinelSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });
        return next(context);
    });

    private sealed class ConfiguredCorsPolicyProvider(Microsoft.Extensions.Options.IOptions<SecurityOptions> options)
        : Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyProvider
    {
        private readonly Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicy _policy =
            new Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicyBuilder()
                .WithOrigins([.. options.Value.CorsOrigins.Select(o => o.TrimEnd('/'))])
                .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                .WithHeaders("Authorization", "Content-Type", "Idempotency-Key", "X-Requested-With", "X-SignalR-User-Agent")
                .AllowCredentials() // SignalR negotiates with credentials
                .Build();

        public Task<Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName) =>
            Task.FromResult<Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicy?>(_policy);
    }
}

/// <summary>
/// 30 failed signature checks per client IP per minute (PL-19). Applied inside the webhook controller after the HMAC
/// check, so a burst of real, signed GitHub deliveries through one tunnel IP is never dropped.
/// </summary>
public sealed class WebhookFailureLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Hardening.WebhookBadSignaturePerMinute,
            Window = Hardening.RateWindow,
        }));

    /// <summary>Counts one failure; returns the wait when the client is over the limit, else null.</summary>
    public TimeSpan? RecordFailure(string clientKey)
    {
        using var lease = _limiter.AttemptAcquire(clientKey);
        if (lease.IsAcquired)
        {
            return null;
        }

        return lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : Hardening.RateWindow;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Refuses to start in Demo or Production while a secret still has its .env.example value (PL-19). Development and
/// test environments are exempt. The values are kept in step with .env.example by a unit test.
/// </summary>
public static class ExampleSecrets
{
    public static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string>
    {
        ["POSTGRES_PASSWORD"] = "sentinel-dev-password",
        ["COLLECTOR_TOKEN"] = "dev-collector-token-change-me",
        ["SENTINEL_JWT_KEY"] = "dev-only-jwt-signing-key-change-me-0123456789",
        ["SENTINEL_PIPELINE_TOKEN"] = "dev-pipeline-token-change-me",
        ["SENTINEL_SEED_PASSWORD"] = "Sentinel!Dev1",
    };

    public static bool IsEnforced(IHostEnvironment environment) =>
        environment.IsProduction() || environment.IsEnvironment("Demo");

    /// <summary>The .env.example names whose example value is still in use.</summary>
    public static IReadOnlyList<string> FindInUse(IConfiguration configuration)
    {
        var found = new List<string>();
        Check("SENTINEL_JWT_KEY", configuration["SENTINEL_JWT_KEY"] ?? configuration["Sentinel:Auth:JwtKey"]);
        Check("SENTINEL_PIPELINE_TOKEN", configuration["SENTINEL_PIPELINE_TOKEN"] ?? configuration["Sentinel:Auth:PipelineToken"]);
        Check("COLLECTOR_TOKEN", configuration["Sentinel:Ingest:CollectorToken"] ?? configuration["COLLECTOR_TOKEN"]);
        Check("SENTINEL_SEED_PASSWORD", configuration["SENTINEL_SEED_PASSWORD"]);

        var connection = configuration.GetConnectionString("Sentinel") ?? configuration["SENTINEL_DB"];
        if (!string.IsNullOrWhiteSpace(connection))
        {
            try
            {
                Check("POSTGRES_PASSWORD", new NpgsqlConnectionStringBuilder(connection).Password);
            }
            catch (ArgumentException)
            {
                // A malformed connection string fails later with a clearer error.
            }
        }

        return found;

        void Check(string name, string? value)
        {
            if (value is not null && string.Equals(value, Values[name], StringComparison.Ordinal))
            {
                found.Add(name);
            }
        }
    }

    public static void EnsureNotInUse(IConfiguration configuration, IHostEnvironment environment)
    {
        if (!IsEnforced(environment))
        {
            return;
        }

        var inUse = FindInUse(configuration);
        if (inUse.Count > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to start in {environment.EnvironmentName}: {string.Join(", ", inUse)} still has the .env.example value. "
                + "Generate new values with scripts/new-secrets.ps1 and put them in .env.");
        }
    }
}
