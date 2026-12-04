using System.Globalization;
using System.Net;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Sandbox;

/// <summary>
/// Removes sandbox containers, volumes and networks (label sentinel.sandbox=true) older than
/// Sentinel:Sandbox:JanitorMaxAge. A crashed worker can leave them behind; the worker runs this at startup.
/// </summary>
public sealed class SandboxJanitor(IDockerClient docker, IClock clock, IOptions<SandboxOptions> options, ILogger<SandboxJanitor> logger)
{
    private static readonly IDictionary<string, IDictionary<string, bool>> LabelFilter =
        new Dictionary<string, IDictionary<string, bool>>
        {
            ["label"] = new Dictionary<string, bool> { [$"{DockerSandboxRunner.LabelSandbox}=true"] = true },
        };

    /// <summary>Returns how many resources were removed.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var cutoff = clock.UtcNow - options.Value.JanitorMaxAge;
        var removed = 0;

        var containers = await docker.Containers.ListContainersAsync(new ContainersListParameters { All = true, Filters = LabelFilter }, ct);
        foreach (var c in containers.Where(c => new DateTimeOffset(DateTime.SpecifyKind(c.Created, DateTimeKind.Utc)) < cutoff))
        {
            removed += await TryAsync(() => docker.Containers.RemoveContainerAsync(c.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, ct), c.ID);
        }

        var volumes = await docker.Volumes.ListAsync(new VolumesListParameters { Filters = LabelFilter }, ct);
        foreach (var v in volumes.Volumes ?? [])
        {
            if (DateTimeOffset.TryParse(v.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created) && created < cutoff)
            {
                removed += await TryAsync(() => docker.Volumes.RemoveAsync(v.Name, true, ct), v.Name);
            }
        }

        var networks = await docker.Networks.ListNetworksAsync(new NetworksListParameters { Filters = LabelFilter }, ct);
        foreach (var n in networks.Where(n => new DateTimeOffset(DateTime.SpecifyKind(n.Created, DateTimeKind.Utc)) < cutoff))
        {
            removed += await TryAsync(() => docker.Networks.DeleteNetworkAsync(n.ID, ct), n.Name);
        }

        if (removed > 0)
        {
            logger.LogInformation("Sandbox janitor removed {Count} leftover containers, volumes and networks", removed);
        }

        return removed;
    }

    private async Task<int> TryAsync(Func<Task> remove, string what)
    {
        try
        {
            await remove();
            return 1;
        }
        catch (DockerApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            logger.LogDebug(ex, "Sandbox janitor skipped {Resource}", what);
            return 0;
        }
    }
}
