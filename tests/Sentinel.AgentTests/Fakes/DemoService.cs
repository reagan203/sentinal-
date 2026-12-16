using Sentinel.Application.Orchestration;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Fakes;

/// <summary>The one service most orchestrator tests are about. Its settings match the demo service's.</summary>
public sealed class DemoService(string name = DemoService.Name, string repositoryId = DemoService.RepositoryId) : IServiceDirectory
{
    public const string Name = "payments-api";
    public const string RepositoryId = "5e6d0a2b-0000-4000-8000-000000000301";
    public const string CiWorkflow = "payments-ci";
    public const string CdWorkflow = "payments-cd";
    public const string RollbackWorkflow = "rollback.yml";

    public Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct) =>
        Task.FromResult(new ServiceContext(name, repositoryId, null, new ServiceDelivery
        {
            CodePath = "demo/PaymentsApi", PatchFolders = ["src", "tests"], SandboxImage = "sentinel-sandbox-payments:current",
            CiWorkflow = CiWorkflow, CdWorkflow = CdWorkflow, RollbackWorkflow = RollbackWorkflow,
        }));
}
