using System.Text.Json.Serialization;
using FluentValidation;
using System.Threading.RateLimiting;
using Sentinel.Api.Auth;
using Sentinel.Api.Controllers;
using Scalar.AspNetCore;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Api;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Api.Hubs;
using Sentinel.Api.Ingest;
using Sentinel.Contracts;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Realtime;
using Sentinel.Infrastructure.Telemetry;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Api.Webhooks;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Remediations;

// Container healthcheck (PL-13): the chiseled image has no shell or curl, so the app probes itself.
// `dotnet Sentinel.Api.dll healthcheck [url]` exits 0 when /health answers 200. Runs before any host is built.
if (args.Length > 0 && string.Equals(args[0], "healthcheck", StringComparison.OrdinalIgnoreCase))
{
    return await HealthProbe.RunAsync(args.Length > 1 ? args[1] : "http://localhost:8080/health");
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers(o => o.Conventions.Add(new ApproverWritesConvention()))
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSentinelProblemDetails();
builder.Services.AddValidatorsFromAssemblyContaining<PageQueryValidator>();
builder.Services.AddOpenApi();
builder.Services.AddRequestDecompression();
builder.Services.AddSentinelPersistence(builder.Configuration);
builder.Services.AddSentinelAdapters(builder.Configuration);
builder.Services.AddSentinelTelemetryIngest(builder.Configuration);
builder.Services.AddSentinelReadModels(builder.Configuration);
builder.Services.AddSentinelJobQueue(builder.Configuration);
builder.Services.AddSentinelWebhookIntake(builder.Configuration);
builder.Services.AddSentinelDeployments(builder.Configuration);
builder.Services.AddSentinelWriteSide(builder.Configuration);
builder.Services.AddOptions<GitHubWebhookOptions>().Configure(o =>
    o.Secret = builder.Configuration["SENTINEL_GITHUB_WEBHOOK_SECRET"] ?? builder.Configuration["Sentinel:GitHub:WebhookSecret"] ?? string.Empty);

// Realtime (PL-09): the hub is a doorbell; IncidentEvents in Postgres is the source of truth.
builder.Services.AddSignalR();
builder.Services.AddSingleton<IIncidentEventBroadcaster, SignalRIncidentEventBroadcaster>();
builder.Services.TryAddSingleton<PersistingEventPublisher>(); // the dev replay endpoint always uses the real publisher
var adapters = builder.Configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new();
if (adapters.Events == AdapterMode.Real)
{
    builder.Services.AddSingleton<IncidentEventListener>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<IncidentEventListener>());
}

builder.Services.AddOptions<IngestOptions>()
    .Bind(builder.Configuration.GetSection(IngestOptions.SectionName))
    .Validate(o => o.CollectorToken.Length == 0 || o.CollectorToken.Length >= 16, "Sentinel:Ingest:CollectorToken must be at least 16 characters.")
    .ValidateOnStart();
builder.Services.AddSentinelAuth(builder.Configuration);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthController.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // GitHub bursts a few events per job; 600 a minute is far above the demo and still bounds a flood (PL-15).
    o.AddPolicy(GitHubWebhookController.RateLimit, _ => RateLimitPartition.GetFixedWindowLimiter(
        "github", _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = async (ctx, ct) =>
        await ctx.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = ctx.HttpContext,
            ProblemDetails = { Status = 429, Title = "Too Many Requests", Detail = "Too many requests; try again in a minute." },
        });
});

var app = builder.Build();

// Command-line modes (deep-end R4): migrations run once, by this command, never at normal startup.
if (args.Length > 0 && CommandLineModes.TryGet(args[0], out var mode))
{
    return await mode(app.Services, CancellationToken.None);
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();               // /openapi/v1.json
    app.MapScalarApiReference().AllowAnonymous();    // /scalar
}

// The Collector's otlphttp exporter gzips request bodies by default.
app.UseRequestDecompression();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.MapHub<IncidentHub>(IncidentHub.Path);

await app.RunAsync();
return 0;

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
