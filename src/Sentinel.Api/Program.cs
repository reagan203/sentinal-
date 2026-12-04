using System.Text.Json.Serialization;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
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

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSentinelProblemDetails();
builder.Services.AddValidatorsFromAssemblyContaining<PageQueryValidator>();
builder.Services.AddOpenApi();
builder.Services.AddRequestDecompression();
builder.Services.AddSentinelPersistence(builder.Configuration);
builder.Services.AddSentinelAdapters(builder.Configuration);
builder.Services.AddSentinelTelemetryIngest(builder.Configuration);
builder.Services.AddSentinelReadModels(builder.Configuration);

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
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, CollectorTokenHandler>(CollectorTokenHandler.SchemeName, null);
builder.Services.AddAuthorization();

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
    app.MapOpenApi();                 // /openapi/v1.json
    app.MapScalarApiReference();      // /scalar
}

// The Collector's otlphttp exporter gzips request bodies by default.
app.UseRequestDecompression();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<IncidentHub>(IncidentHub.Path);

await app.RunAsync();
return 0;

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
