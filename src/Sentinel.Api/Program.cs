using System.Text.Json.Serialization;
using FluentValidation;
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
using Sentinel.Infrastructure.Settings;
using Sentinel.Infrastructure.Telemetry;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Api.Webhooks;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Remediations;
using Sentinel.Infrastructure.Observability;

// Container healthcheck (PL-13): the chiseled image has no shell or curl, so the app probes itself.
// `dotnet Sentinel.Api.dll healthcheck [url]` exits 0 when /health answers 200. Runs before any host is built.
if (HealthProbe.IsRequested(args))
{
    return await HealthProbe.RunAsync(args, "http://localhost:8080/health");
}

var builder = WebApplication.CreateBuilder(args);
await builder.AddSavedSettingsAsync(SettingHost.Api); // PL-25: before anything reads the configuration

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
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddOptions<GitHubWebhookOptions>().Configure(o =>
    o.Secret = builder.Configuration["SENTINEL_GITHUB_WEBHOOK_SECRET"] ?? builder.Configuration["Sentinel:GitHub:WebhookSecret"] ?? string.Empty);

// Realtime (PL-09): the hub is a doorbell; IncidentEvents in Postgres is the source of truth.
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = Hardening.MaxHubMessageBytes);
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
    .Validate(o => o.CollectorToken.Length is 0 or >= AuthOptions.MinSharedTokenLength, $"Sentinel:Ingest:CollectorToken must be at least {AuthOptions.MinSharedTokenLength} characters.")
    .ValidateOnStart();
builder.Services.AddSentinelAuth(builder.Configuration);
builder.AddSentinelHardening(); // PL-19: rate limits, body limits, CORS
// PL-02: /health/live, /health/ready, and traces + metrics to the Collector when OTEL_EXPORTER_OTLP_ENDPOINT is set.
builder.Services.AddSentinelHealthChecks(builder.Configuration, includeTelemetry: true);
builder.Services.AddSentinelSelfTelemetry(builder.Configuration, "sentinel-api", aspNetCore: true);

var app = builder.Build();

// Command-line modes (deep-end R4): migrations run once, by this command, never at normal startup.
if (args.Length > 0 && CommandLineModes.TryGet(args[0], out var mode))
{
    return await mode(app.Services, CancellationToken.None);
}

// PL-19: Demo and Production never run on the .env.example secrets.
ExampleSecrets.EnsureNotInUse(app.Configuration, app.Environment);

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseSentinelSecurityHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();               // /openapi/v1.json
    app.MapScalarApiReference().AllowAnonymous();    // /scalar
}

// The Collector's otlphttp exporter gzips request bodies by default.
app.UseRequestDecompression();
app.UseCors(Hardening.CorsPolicy);
app.UseAuthentication();
app.UseTemporaryPasswordGate();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.MapHub<IncidentHub>(IncidentHub.Path);
app.MapSentinelHealth();

await app.RunAsync();
return 0;

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
