using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Sentinel.Contracts;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Observability;
using Sentinel.Worker;
using Sentinel.Worker.Jobs;

// Container healthcheck (PL-02): `dotnet Sentinel.Worker.dll healthcheck [url]` exits 0 when the URL answers 2xx.
if (args.Length > 0 && string.Equals(args[0], "healthcheck", StringComparison.OrdinalIgnoreCase))
{
    return await WorkerHealthProbe.RunAsync(args.Length > 1 ? args[1] : "http://localhost:8081/health/ready");
}

// A web host only for /health/live and /health/ready on :8081 (Sentinel:Worker:HealthUrls); no other endpoints.
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Sentinel:Worker:HealthUrls"] ?? "http://0.0.0.0:8081");
builder.Services.AddSentinelAdapters(builder.Configuration);
builder.Services.AddSentinelWorker(builder.Configuration);
if (builder.Environment.IsDevelopment())
{
    builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, DevSleepHandler>());
}

var health = builder.Services.AddSentinelHealthChecks(builder.Configuration, includeTelemetry: false)
    .AddCheck<JobLoopHealthCheck>("job-loop", HealthStatus.Unhealthy, [SentinelHealthChecks.ReadyTag]);
var adapters = builder.Configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new();
if (adapters.Sandbox == AdapterMode.Real)
{
    health.AddCheck<DockerHealthCheck>("docker", HealthStatus.Unhealthy, [SentinelHealthChecks.ReadyTag], SentinelHealthChecks.CheckTimeout);
}

builder.Services.AddHostedService<PlatformGaugeRefresher>();
builder.Services.AddSentinelSelfTelemetry(builder.Configuration, "sentinel-worker", aspNetCore: false);

var app = builder.Build();
app.MapSentinelHealth();
await app.RunAsync();
return 0;
