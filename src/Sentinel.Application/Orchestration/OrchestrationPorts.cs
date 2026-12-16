using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

/// <param name="ServiceName">OpenTelemetry service.name.</param>
/// <param name="RepositoryId">Repositories.Id, or empty when the service has no repository or the choice is unclear.</param>
/// <param name="Environments">The service's environment names; null when the directory does not know them.</param>
/// <param name="Delivery">How fixes for the service are written, tested and shipped; null when nothing is set up.</param>
public sealed record ServiceContext(string ServiceName, string RepositoryId, IReadOnlyList<string>? Environments = null, ServiceDelivery? Delivery = null)
{
    /// <summary>The service's code as the agents, the sandbox and the gateway get it. Null: no path is writable.</summary>
    public CodeProject? Project => Delivery is { CodePath: { } svcPath }
        ? new CodeProject(svcPath, Delivery.PatchFolders, Delivery.SandboxImage, Delivery.DatabaseConnectionName)
        : null;
}

public sealed record DeploymentFacts(
    Guid Id,
    Guid? IncidentId,
    string ServiceName,
    string Environment,
    string Version,
    DeploymentType Type,
    DateTimeOffset DeployedAt);

public interface IServiceDirectory
{
    Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct);
}

public interface IRollbackProposer
{
    Task<string?> ProposeAsync(Guid serviceId, string environment, string reason, CancellationToken ct);
}

public interface IIncidentLocator
{
    Task<Guid?> FindIncidentIdByRemediationAsync(Guid remediationId, CancellationToken ct);
}

public interface IDeploymentCatalog
{
    Task<DeploymentFacts?> GetAsync(Guid deploymentId, CancellationToken ct);

    Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct);
}
