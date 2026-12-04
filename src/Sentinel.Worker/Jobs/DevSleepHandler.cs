using Sentinel.Infrastructure.Jobs;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// "dev.sleep" (Development only): sleeps payload.seconds (default 20), honouring cancellation. Used by
/// scripts/kill-worker-test.ps1 to have a job running when the worker is killed.
/// </summary>
public sealed class DevSleepHandler : IJobHandler
{
    public const string JobKind = "dev.sleep";

    public string Kind => JobKind;

    public Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var seconds = context.Payload is { } p && p.TryGetProperty("seconds", out var s) && s.TryGetInt32(out var n) ? Math.Clamp(n, 1, 600) : 20;
        return Task.Delay(TimeSpan.FromSeconds(seconds), ct);
    }
}
