using Microsoft.Extensions.Options;
using Sentinel.Domain;

namespace Sentinel.Application.Orchestration;

public sealed record ServiceContext(string ServiceName, string RepositoryId);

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

public sealed class ConfiguredServiceDirectory(IOptions<OrchestrationOptions> cfgOpts) : IServiceDirectory
{
    public Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct) =>
        Task.FromResult(new ServiceContext(cfgOpts.Value.cfgServiceName, cfgOpts.Value.cfgRepositoryId));
}

public sealed class UnwiredIncidentLocator : IIncidentLocator
{
    public Task<Guid?> FindIncidentIdByRemediationAsync(Guid remediationId, CancellationToken ct) =>
        throw new InvalidOperationException(
            $"No {nameof(IIncidentLocator)} is registered. The platform must register one before AddSentinelOrchestration so approvals and pipeline events can reach their incident.");
}

public sealed class UnwiredDeploymentCatalog : IDeploymentCatalog
{
    public Task<DeploymentFacts?> GetAsync(Guid deploymentId, CancellationToken ct) => throw Unwired();

    public Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct) => throw Unwired();

    private static InvalidOperationException Unwired() => new(
        $"No {nameof(IDeploymentCatalog)} is registered. The platform must register one before AddSentinelOrchestration so deployments can be verified.");
}
