using Docker.DotNet;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// Removes sandbox containers, volumes and networks a crashed worker left behind (PL-17). Registered only when
/// Sentinel:Adapters:Sandbox = Real. A failure here is logged, never fatal: Docker may still be starting.
/// </summary>
public sealed class SandboxJanitorOnStart(SandboxJanitor janitor, ILogger<SandboxJanitorOnStart> logger) : IWorkerStartupTask
{
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await janitor.SweepAsync(ct);
        }
        catch (Exception ex) when (ex is DockerApiException or HttpRequestException or IOException or TimeoutException)
        {
            logger.LogWarning(ex, "Sandbox janitor could not reach Docker; leftovers will be removed on the next start");
        }
    }
}
