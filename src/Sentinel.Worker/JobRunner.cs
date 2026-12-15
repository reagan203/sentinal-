using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.Worker;

/// <summary>
/// Runs jobs from the Jobs table (PL-10). N slots each loop: claim (FOR UPDATE SKIP LOCKED, database clock), run
/// the handler in its own DI scope with a heartbeat that extends the lease, then complete or fail with the fencing
/// token. A lost lease cancels the handler at once (deep-end O2). Durable timers are just jobs with a future
/// NotBefore (O4). The stored traceparent becomes the parent of the job's Activity (T9).
/// </summary>
public sealed partial class JobRunner(
    JobQueue queue,
    IServiceScopeFactory scopes,
    IOptions<JobOptions> options,
    IStartupGate gate,
    IEnumerable<IWorkerStartupTask> startupTasks,
    ILogger<JobRunner> logger) : BackgroundService
{
    public static readonly ActivitySource Source = new("Sentinel.Worker");

    private readonly JobOptions _options = options.Value;
    private long _lastLoopTimestamp; // 0 until the startup gate has passed and a slot has looped once

    /// <summary>
    /// Time since a slot last claimed (or tried to) or a running job last renewed its lease. The worker's
    /// /health/ready reports Unhealthy when this is null (not started yet) or older than 10 s (PL-02).
    /// </summary>
    public TimeSpan? SinceLastLoop
    {
        get
        {
            var last = Interlocked.Read(ref _lastLoopTimestamp);
            return last == 0 ? null : Stopwatch.GetElapsedTime(last);
        }
    }

    private void MarkLoop() => Interlocked.Exchange(ref _lastLoopTimestamp, Stopwatch.GetTimestamp());
    private readonly CancellationTokenSource _hardStop = new();

    public string WorkerId { get; } = string.IsNullOrWhiteSpace(options.Value.WorkerId)
        ? $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..6]}"
        : options.Value.WorkerId;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await gate.WaitAsync(stoppingToken);
            foreach (var task in startupTasks)
            {
                await task.RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        LogStarted(logger, WorkerId, _options.Slots);
        var slots = Enumerable.Range(0, _options.Slots).Select(i => SlotLoopAsync(i, stoppingToken)).ToList();
        slots.Add(SweepLoopAsync(stoppingToken));
        await Task.WhenAll(slots);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Stop claiming now; running jobs get ShutdownGrace, then are cancelled and released.
        var stop = base.StopAsync(cancellationToken);
        _hardStop.CancelAfter(_options.ShutdownGrace);
        await stop;
    }

    public override void Dispose()
    {
        _hardStop.Dispose();
        base.Dispose();
    }

    private async Task SlotLoopAsync(int slot, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            ClaimedJob? job;
            try
            {
                job = await queue.ClaimAsync(WorkerId, stopping);
                MarkLoop();
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogClaimFailed(logger, slot, ex);
                job = null;
            }

            if (job is null)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, stopping);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            await RunAsync(job);
        }
    }

    private async Task RunAsync(ClaimedJob job)
    {
        using var leaseLost = new CancellationTokenSource();
        using var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(leaseLost.Token, _hardStop.Token);
        using var heartbeatStop = new CancellationTokenSource();

        var parent = job.TraceParent is not null && ActivityContext.TryParse(job.TraceParent, null, out var ctx) ? ctx : default;
        using var activity = Source.StartActivity($"job {job.Kind}", ActivityKind.Consumer, parent);
        activity?.SetTag("sentinel.job.id", job.Id);
        activity?.SetTag("sentinel.job.kind", job.Kind);
        activity?.SetTag("sentinel.job.attempt", job.Attempts);
        if (job.IncidentId is { } incident)
        {
            activity?.SetTag("sentinel.incident.id", incident);
        }

        var context = new JobContext(job.Id, job.Kind, job.IncidentId, job.Payload, job.Attempts, job.FencingToken, job.TraceParent);
        var heartbeat = HeartbeatLoopAsync(job, leaseLost, heartbeatStop.Token);
        LogClaimed(logger, job.Id, job.Kind, job.Attempts, job.FencingToken);

        Exception? failure = null;
        var retryable = true;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetServices<IJobHandler>().FirstOrDefault(h => h.Kind == job.Kind);
            if (handler is null)
            {
                retryable = false;
                throw new InvalidOperationException($"No IJobHandler is registered for kind '{job.Kind}'.");
            }

            using (AmbientJob.Enter(context))
            {
                await handler.HandleAsync(context, handlerCts.Token);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            await heartbeatStop.CancelAsync();
            await heartbeat;
        }

        // Writes below must not be cancelled by shutdown: they are what makes shutdown clean.
        var ct = CancellationToken.None;
        try
        {
            if (leaseLost.IsCancellationRequested)
            {
                LogLeaseLost(logger, job.Id, job.FencingToken);
                activity?.SetStatus(ActivityStatusCode.Error, "lease lost");
            }
            else if (failure is null)
            {
                if (!await queue.CompleteAsync(job.Id, job.FencingToken, context.Continuations, ct))
                {
                    LogLeaseLost(logger, job.Id, job.FencingToken);
                }
                else
                {
                    PlatformMetrics.JobCompleted(job.Kind, Stopwatch.GetElapsedTime(started));
                    LogCompleted(logger, job.Id, job.Kind, context.Continuations.Count);
                }
            }
            else if (_hardStop.IsCancellationRequested && failure is OperationCanceledException)
            {
                await queue.ReleaseAsync(job.Id, job.FencingToken, ct);
                LogReleased(logger, job.Id);
            }
            else
            {
                activity?.SetStatus(ActivityStatusCode.Error, failure.Message);
                var outcome = await queue.FailAsync(job.Id, job.FencingToken, failure.ToString(), retryable, ct);
                if (outcome is FailOutcome.Dead or FailOutcome.Failed)
                {
                    LogDead(logger, job.Id, job.Kind, outcome, failure);
                }
                else
                {
                    LogFailed(logger, job.Id, job.Kind, outcome, failure.Message);
                }
            }
        }
        catch (Exception ex)
        {
            // The lease will expire and another worker will retry.
            LogFinishFailed(logger, job.Id, ex);
        }
    }

    private async Task HeartbeatLoopAsync(ClaimedJob job, CancellationTokenSource leaseLost, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(_options.HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                bool held;
                try
                {
                    held = await queue.HeartbeatAsync(job.Id, job.FencingToken, stop);
                    MarkLoop();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogHeartbeatFailed(logger, job.Id, ex);
                    continue; // transient; the lease is long enough for another try
                }

                if (!held)
                {
                    await leaseLost.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // job finished
        }
    }

    private async Task SweepLoopAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(_options.LeaseDuration);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    var dead = await queue.BuryExpiredAsync(stopping);
                    if (dead > 0)
                    {
                        LogBuried(logger, dead);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogSweepFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job runner {WorkerId} started with {Slots} slots")]
    private static partial void LogStarted(ILogger logger, string workerId, int slots);

    [LoggerMessage(Level = LogLevel.Information, Message = "Claimed job {JobId} ({Kind}) attempt {Attempt}, fencing token {Token}")]
    private static partial void LogClaimed(ILogger logger, Guid jobId, string kind, int attempt, long token);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} ({Kind}) done; {Continuations} follow-up job(s) scheduled")]
    private static partial void LogCompleted(ILogger logger, Guid jobId, string kind, int continuations);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Lost the lease on job {JobId} (fencing token {Token} is stale); its result was discarded")]
    private static partial void LogLeaseLost(ILogger logger, Guid jobId, long token);

    [LoggerMessage(Level = LogLevel.Information, Message = "Released job {JobId} on shutdown")]
    private static partial void LogReleased(ILogger logger, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} ({Kind}) failed: {Outcome}. {Error}")]
    private static partial void LogFailed(ILogger logger, Guid jobId, string kind, FailOutcome outcome, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} ({Kind}) gave up: {Outcome}")]
    private static partial void LogDead(ILogger logger, Guid jobId, string kind, FailOutcome outcome, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not record the result of job {JobId}; its lease will expire and it will be retried")]
    private static partial void LogFinishFailed(ILogger logger, Guid jobId, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Heartbeat for job {JobId} failed")]
    private static partial void LogHeartbeatFailed(ILogger logger, Guid jobId, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job claim failed in slot {Slot}")]
    private static partial void LogClaimFailed(ILogger logger, int slot, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweeping expired job leases failed")]
    private static partial void LogSweepFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Count} job(s) marked Dead: lease expired on the last attempt")]
    private static partial void LogBuried(ILogger logger, int count);
}
