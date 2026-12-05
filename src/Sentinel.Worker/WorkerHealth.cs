using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Observability;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.Worker;

/// <summary>
/// The job loop is alive: a slot claimed (or tried to) or a running job renewed its lease recently. The limit is
/// 10 s, or 1.5 heartbeat intervals when that is longer (every slot may be busy with a long sandbox run).
/// </summary>
public sealed class JobLoopHealthCheck(JobRunner runner, IOptions<JobOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Assess(runner.SinceLastLoop, Limit(options.Value), context.Registration.FailureStatus));

    /// <summary>10 s, or 1.5 heartbeat intervals when that is longer.</summary>
    public static TimeSpan Limit(JobOptions options) => TimeSpan.FromSeconds(Math.Max(10, options.HeartbeatInterval.TotalSeconds * 1.5));

    public static HealthCheckResult Assess(TimeSpan? sinceLastLoop, TimeSpan limit, HealthStatus failureStatus) => sinceLastLoop switch
    {
        null => new HealthCheckResult(failureStatus, "job loop not started (waiting for migrations?)"),
        { } s when s > limit => new HealthCheckResult(failureStatus, $"last loop {s.TotalSeconds:0} s ago (limit {limit.TotalSeconds:0} s)"),
        { } s => HealthCheckResult.Healthy($"last loop {s.TotalSeconds:0.0} s ago"),
    };
}

/// <summary>
/// Sets the sentinel_jobs_queued and sentinel_incidents_open gauges every 15 s from two cheap COUNT queries, so the
/// observable callbacks never touch the database (deep-end T11).
/// </summary>
public sealed partial class PlatformGaugeRefresher(IDbContextFactory<SentinelDbContext> contexts, IClock clock, ILogger<PlatformGaugeRefresher> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRefreshFailed(logger, ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = clock.UtcNow;
        PlatformMetrics.SetJobsQueued(await db.Jobs.CountAsync(j => j.Status == JobStatus.Queued && j.NotBefore <= now, ct));
        PlatformMetrics.SetIncidentsOpen(await db.Incidents.CountAsync(i => i.State != IncidentState.Resolved && i.State != IncidentState.Closed, ct));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Platform gauge refresh failed: {Error}")]
    private static partial void LogRefreshFailed(ILogger logger, string error);
}

/// <summary>`dotnet Sentinel.Worker.dll healthcheck [url]` for the compose healthcheck (no curl in the image).</summary>
internal static class WorkerHealthProbe
{
    public static async Task<int> RunAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await http.GetAsync(new Uri(url));
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            await Console.Error.WriteLineAsync($"healthcheck {url}: {ex.Message}");
            return 1;
        }
    }
}
