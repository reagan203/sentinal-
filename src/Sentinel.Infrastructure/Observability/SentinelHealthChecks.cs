using System.Text.Json;
using Docker.DotNet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.GitHub;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Telemetry;

namespace Sentinel.Infrastructure.Observability;

/// <summary>Sentinel:Health. Where the dependency probes go.</summary>
public sealed class HealthOptions
{
    public const string SectionName = "Sentinel:Health";

    /// <summary>The Collector's health_check extension (deploy/otel-collector.yaml).</summary>
    public Uri CollectorUrl { get; set; } = new("http://localhost:13133/");
}

/// <summary>
/// PL-02 slice B. /health/live answers while the process runs (no dependencies). /health/ready checks dependencies:
/// Postgres is required (Unhealthy → 503); Prometheus, the Collector, the GitHub installation token and the Docker
/// daemon are reported as Degraded (still 200), because Sentinel keeps working on its polling and fake paths
/// without them. Both answer JSON: status, durationMs, and each check with its status, duration and description.
/// </summary>
public static class SentinelHealthChecks
{
    public const string ReadyTag = "ready";
    public const string HttpClientName = "sentinel-health";

    /// <summary>Per-check budget, so /health/ready answers inside the 5 s compose healthcheck timeout.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    /// <summary>One call to a dependency; shorter than the check, so a slow one is reported instead of cancelled.</summary>
    internal static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Checks shared by the API and the worker.</summary>
    public static IHealthChecksBuilder AddSentinelHealthChecks(this IServiceCollection services, IConfiguration configuration, bool includeTelemetry)
    {
        services.AddOptions<HealthOptions>().Bind(configuration.GetSection(HealthOptions.SectionName));
        services.AddOptions<PrometheusOptions>().Bind(configuration.GetSection(PrometheusOptions.SectionName));
        services.AddHttpClient(HttpClientName, c => c.Timeout = CallTimeout);

        var builder = services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("postgres", HealthStatus.Unhealthy, [ReadyTag], CheckTimeout);
        if (includeTelemetry)
        {
            builder
                .AddTypeActivatedCheck<HttpReadyHealthCheck>("prometheus", HealthStatus.Degraded, [ReadyTag], "prometheus")
                .AddTypeActivatedCheck<HttpReadyHealthCheck>("collector", HealthStatus.Degraded, [ReadyTag], "collector");
        }

        var adapters = configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new();
        if (adapters.Pipeline == AdapterMode.Real || adapters.Repository == AdapterMode.Real)
        {
            builder.AddCheck<GitHubTokenHealthCheck>("github-token", HealthStatus.Degraded, [ReadyTag], CheckTimeout);
        }

        return builder;
    }

    /// <summary>Maps /health/live and /health/ready, anonymous.</summary>
    public static IEndpointRouteBuilder MapSentinelHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteJsonAsync }).AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadyTag), ResponseWriter = WriteJsonAsync }).AllowAnonymous();
        return endpoints;
    }

    public static Task WriteJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var body = new
        {
            status = report.Status.ToString(),
            durationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 1),
                description = e.Value.Description,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body), context.RequestAborted);
    }
}

/// <summary>SELECT 1 through the pooled context factory.</summary>
public sealed class PostgresHealthCheck(IDbContextFactory<SentinelDbContext> contexts) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy("SELECT 1 ok")
                : new HealthCheckResult(context.Registration.FailureStatus, "cannot connect");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, ex.GetType().Name);
        }
    }
}

/// <summary>GET on Prometheus /-/ready or the Collector health_check extension.</summary>
public sealed class HttpReadyHealthCheck(string target, IHttpClientFactory http, IOptions<PrometheusOptions> prometheus, IOptions<HealthOptions> health) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var url = target == "prometheus" ? new Uri(prometheus.Value.BaseUrl, "/-/ready") : health.Value.CollectorUrl;
        try
        {
            using var response = await http.CreateClient(SentinelHealthChecks.HttpClientName).GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy($"{url.Authority} {(int)response.StatusCode}")
                : new HealthCheckResult(context.Registration.FailureStatus, $"{url.Authority} {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"{url.Authority} unreachable");
        }
    }
}

/// <summary>An installation token can be minted (cached for most of its hour, so this is cheap).</summary>
public sealed class GitHubTokenHealthCheck(GitHubTokenProvider tokens) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var token = await tokens.GetTokenAsync(cancellationToken);
            return string.IsNullOrEmpty(token)
                ? new HealthCheckResult(context.Registration.FailureStatus, "no GitHub credentials configured")
                : HealthCheckResult.Healthy("installation token ok");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, ex.GetType().Name);
        }
    }
}

/// <summary>Worker only, when Sandbox=Real: the Docker daemon answers a ping.</summary>
public sealed class DockerHealthCheck(IDockerClient docker) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SentinelHealthChecks.CallTimeout);
            await docker.System.PingAsync(timeout.Token);
            return HealthCheckResult.Healthy("docker ping ok");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, ex.GetType().Name);
        }
    }
}
