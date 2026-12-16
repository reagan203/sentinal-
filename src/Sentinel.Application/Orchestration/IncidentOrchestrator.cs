using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

public sealed partial class IncidentOrchestrator : IOrchestrator
{
    private readonly IIncidentStore _incStore;
    private readonly IEventPublisher _evtPublisher;
    private readonly IJobScheduler _jobScheduler;
    private readonly IReadOnlyList<IIncidentAgent> _agtList;
    private readonly ISandboxRunner _sbxRunner;
    private readonly IPipelineGateway _prGateway;
    private readonly IDeploymentVerifier _depVerifier;
    private readonly IDeploymentCatalog _depCatalog;
    private readonly IIncidentLocator _incLocator;
    private readonly IServiceDirectory _svcDirectory;
    private readonly LlmUsageMeter _llmMeter;
    private readonly IClock _tsClock;
    private readonly OrchestrationOptions _cfgOpts;
    private readonly ILogger<IncidentOrchestrator> _orchLogger;
    private readonly IRollbackProposer? _rbProposer;
    private readonly IRepositoryReader? _rpoReader;

    public IncidentOrchestrator(
        IIncidentStore incStore,
        IEventPublisher evtPublisher,
        IJobScheduler jobScheduler,
        IEnumerable<IIncidentAgent> agtList,
        ISandboxRunner sbxRunner,
        IPipelineGateway prGateway,
        IDeploymentVerifier depVerifier,
        IDeploymentCatalog depCatalog,
        IIncidentLocator incLocator,
        IServiceDirectory svcDirectory,
        LlmUsageMeter llmMeter,
        IClock tsClock,
        IOptions<OrchestrationOptions> cfgOpts,
        ILogger<IncidentOrchestrator> orchLogger,
        IRollbackProposer? rbProposer = null,
        IRepositoryReader? rpoReader = null)
    {
        _rpoReader = rpoReader;
        _rbProposer = rbProposer;
        _incStore = incStore;
        _evtPublisher = evtPublisher;
        _jobScheduler = jobScheduler;
        _agtList = agtList.ToList();
        _sbxRunner = sbxRunner;
        _prGateway = prGateway;
        _depVerifier = depVerifier;
        _depCatalog = depCatalog;
        _incLocator = incLocator;
        _svcDirectory = svcDirectory;
        _llmMeter = llmMeter;
        _tsClock = tsClock;
        _cfgOpts = cfgOpts.Value;
        _orchLogger = orchLogger;
    }

    public async Task StartInvestigationAsync(Guid incId, CancellationToken ct)
    {
        var incData = await LoadAsync(incId, ct);
        LogStep(_orchLogger, incData.Key, incData.State.ToString());

        switch (incData.State)
        {
            case IncidentState.Detected:
                await BeginInvestigatingAsync(incData, ct);
                break;
            case IncidentState.Investigating:
                await RunAnalysisStepAsync(incData, AgentNames.Investigation, IncidentState.Diagnosing, "Investigation complete; diagnosing", ct);
                break;
            case IncidentState.Diagnosing:
                await RunAnalysisStepAsync(incData, AgentNames.Diagnosis, IncidentState.AnalyzingCode, "Diagnosis complete; analyzing code", ct);
                break;
            case IncidentState.AnalyzingCode:
                await RunAnalysisStepAsync(incData, AgentNames.CodeAnalysis, IncidentState.Remediating, "Code analysis complete; generating a fix", ct);
                break;
            case IncidentState.Remediating:
                await RunRemediationAsync(incData, ct);
                break;
            case IncidentState.Validating:
                await RunValidationAsync(incData, ct);
                break;
            case IncidentState.ValidationFailed or IncidentState.Rejected or IncidentState.CIFailed:
                await RetryOrEscalateAsync(incData, [], ct);
                break;
            case IncidentState.Approved:
                await OpenPullRequestAsync(incData, ct);
                break;
            case IncidentState.VerifyingStaging:
                await VerifyStagingAsync(incData, ct);
                break;
            case IncidentState.VerifyingRecovery:
                await VerifyRecoveryAsync(incData, ct);
                break;
            case IncidentState.StagingRegression:
                await HaltAsync(incData, [], "Staging regressed after the fix was deployed", ct);
                break;
            case IncidentState.RolledBack:
                await HaltAsync(incData, [], "Production was rolled back; the fix needs a human", ct);
                break;
            default:
                LogNothingToDo(_orchLogger, incData.Key, incData.State.ToString());
                break;
        }
    }

    public async Task OnApprovalAsync(Guid remId, ApprovalDecision decision, CancellationToken ct)
    {
        var remLookup = await FindRemediationAsync(remId, ct);
        if (remLookup is not (var incData, var remData)) return;

        LogApproval(_orchLogger, incData.Key, remData.Kind.ToString(), decision.ToString());

        if (remData.Kind == RemediationKind.Rollback)
        {
            await ApplyRollbackDecisionAsync(incData, decision, ct);
            return;
        }

        if (!IsLatestCodePatch(incData, remData))
        {
            LogStaleRemediation(_orchLogger, incData.Key, remId, "approval");
            return;
        }

        if (decision == ApprovalDecision.Approved)
            await ApplyApprovalAsync(incData, remData, ct);
        else
            await ApplyRejectionAsync(incData, remData, ct);
    }

    public async Task OnPipelineEventAsync(PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (evtPipeline.RemediationId is not { } remId) return;
        var remLookup = await FindRemediationAsync(remId, ct);
        if (remLookup is not (var incData, var remData)) return;

        LogPipelineEvent(_orchLogger, incData.Key, evtPipeline.Workflow, evtPipeline.Job ?? "-",
            evtPipeline.Status.ToString(), evtPipeline.Conclusion?.ToString() ?? "-");

        if (remData.Kind == RemediationKind.Rollback)
        {
            await ApplyRollbackRunAsync(incData, evtPipeline, ct);
            return;
        }

        if (!IsLatestCodePatch(incData, remData))
        {
            LogStaleRemediation(_orchLogger, incData.Key, remId, evtPipeline.Workflow);
            return;
        }

        if (IsWorkflow(evtPipeline, PipelineWorkflows.PullRequest))
        {
            await ApplyPullRequestAsync(incData, evtPipeline, ct);
            return;
        }

        var svcDelivery = (await _svcDirectory.GetAsync(incData.ServiceId, ct)).Delivery;
        if (IsWorkflow(evtPipeline, svcDelivery?.CiWorkflow))
            await ApplyCiRunAsync(incData, evtPipeline, ct);
        else if (IsWorkflow(evtPipeline, svcDelivery?.CdWorkflow))
            await ApplyCdRunAsync(incData, evtPipeline, ct);
    }

    public async Task OnDeploymentAsync(Guid depId, CancellationToken ct)
    {
        var depFacts = await _depCatalog.GetAsync(depId, ct);
        if (depFacts?.IncidentId is not { } incId)
        {
            LogDeploymentWithoutIncident(_orchLogger, depId);
            return;
        }

        var incData = await LoadAsync(incId, ct);
        LogDeployment(_orchLogger, incData.Key, depId, depFacts.Environment, depFacts.Type.ToString());
        await ApplyDeploymentAsync(incData, depFacts, ct);
    }

    private async Task<Incident> LoadAsync(Guid incId, CancellationToken ct) =>
        await _incStore.GetAsync(incId, ct) ?? throw new NotFoundException("Incident", incId);

    private async Task<(Incident Incident, Remediation Remediation)?> FindRemediationAsync(Guid remId, CancellationToken ct)
    {
        var incId = await _incLocator.FindIncidentIdByRemediationAsync(remId, ct);
        if (incId is null)
        {
            LogUnknownRemediation(_orchLogger, remId);
            return null;
        }

        var incData = await LoadAsync(incId.Value, ct);
        var remData = incData.Remediations.FirstOrDefault(r => r.Id == remId);
        if (remData is null)
        {
            LogUnknownRemediation(_orchLogger, remId);
            return null;
        }

        return (incData, remData);
    }

    private static bool IsWorkflow(PipelineEvent evtPipeline, string? cfgWorkflow) =>
        cfgWorkflow is not null && string.Equals(evtPipeline.Workflow, cfgWorkflow, StringComparison.OrdinalIgnoreCase);
}
