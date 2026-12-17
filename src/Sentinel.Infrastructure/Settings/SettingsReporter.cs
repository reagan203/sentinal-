using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Settings;

public sealed record ReportedCheck(string Name, string Status, string? Description);

/// <summary>HostReports.Report: what a process runs with. The API cannot see the worker's environment, so the worker says it.</summary>
public sealed record HostReportBody(IReadOnlyDictionary<string, string> Base, IReadOnlyDictionary<string, string> Running,
    IReadOnlyDictionary<string, bool> Secrets, IReadOnlyList<ReportedCheck> Checks)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>Writes this process's row in HostReports when it starts, every 5 s in its first minute and every 30 s after that (PL-25).</summary>
public sealed partial class SettingsReporter(RunningSettings running, IDbContextFactory<SentinelDbContext> contexts, HealthCheckService health,
    IClock clock, ILogger<SettingsReporter> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    /// <summary>The first report is written before everything runs (the worker's job loop), and people look right after a restart.</summary>
    private static readonly TimeSpan EveryAtStart = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Start = TimeSpan.FromMinutes(1);

    /// <summary>A process that has been silent for longer is shown as not running.</summary>
    public static readonly TimeSpan OnlineWithin = Every * 3;

    private readonly DateTimeOffset _startedAt = clock.UtcNow;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (running.LoadError is { } error)
        {
            LogNotLoaded(logger, error);
        }
        else if (!running.Enabled)
        {
            LogIgnored(logger);
        }

        var failing = false;
        using var timer = new PeriodicTimer(EveryAtStart);
        try
        {
            do
            {
                try
                {
                    await ReportAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                    {
                        LogFailed(logger, ex.GetType().Name); // once, not every 30 s: /health/ready reports a database that is down
                    }

                    failing = true;
                }

                if (timer.Period != Every && clock.UtcNow - _startedAt >= Start)
                {
                    timer.Period = Every;
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    public async Task ReportAsync(CancellationToken ct)
    {
        var result = await health.CheckHealthAsync(ct);
        var checks = result.Entries.Select(e => new ReportedCheck(e.Key, e.Value.Status.ToString(), e.Value.Description)).ToList();
        var body = JsonSerializer.Serialize(new HostReportBody(running.Base, running.Running, running.Secrets, checks), HostReportBody.Json);
        var host = running.Host.ToString();
        var now = clock.UtcNow;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "HostReports" ("Host", "StartedAt", "ReportedAt", "Report") VALUES ({host}, {_startedAt}, {now}, {body}::jsonb)
            ON CONFLICT ("Host") DO UPDATE SET "StartedAt" = EXCLUDED."StartedAt", "ReportedAt" = EXCLUDED."ReportedAt", "Report" = EXCLUDED."Report"
            """, ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The saved settings could not be read ({Error}); running with this process's own environment and sign-up off. Restart to apply them")]
    private static partial void LogNotLoaded(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sentinel:Settings:Enabled is false: the saved settings are ignored")]
    private static partial void LogIgnored(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not report the running settings ({Error}); trying again until it works")]
    private static partial void LogFailed(ILogger logger, string error);
}
