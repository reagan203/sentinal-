using Microsoft.AspNetCore.Authentication;
using Sentinel.Api;
using Sentinel.Api.Ingest;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Telemetry;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddRequestDecompression();
builder.Services.AddSentinelPersistence(builder.Configuration);
builder.Services.AddSentinelAdapters(builder.Configuration);
builder.Services.AddSentinelTelemetryIngest(builder.Configuration);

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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// The Collector's otlphttp exporter gzips request bodies by default.
app.UseRequestDecompression();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

await app.RunAsync();
return 0;

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
