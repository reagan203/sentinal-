using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

public sealed partial class IncidentOrchestrator
{
    private const int evtSummaryMax = 280;
    private const int evtTextMax = 500;
    private const int prTextMax = 4000;
    private const int prTitleMax = 120;
    // What a failed attempt tells the next one: enough to learn from, small enough for the prompt.
    private const int fbkDiffMax = 3000;
    private const int fbkLogMax = 2000;
    private const int fbkTestsMax = 20;
    private const int agtSummaryMax = 8000;

    private sealed record PendingEvent(string Type, object Payload);

    private void Transition(Incident incData, List<PendingEvent> evtPending, IncidentState incTo, string evtReason)
    {
        var incFrom = incData.State;
        incData.TransitionTo(incTo);
        evtPending.Add(new(IncidentEventTypes.IncidentStateChanged, new { from = incFrom.ToString(), to = incTo.ToString(), reason = Clip(evtReason, evtTextMax) }));

        if (incTo == IncidentState.Escalated)
        {
            evtPending.Add(new(IncidentEventTypes.IncidentEscalated, new { reason = Clip(evtReason, evtSummaryMax), lastState = incFrom.ToString() }));
            LogEscalation(_orchLogger, incData.Key, incFrom.ToString(), Clip(evtReason, evtTextMax));
        }
    }

    private void AdvanceAlong(Incident incData, List<PendingEvent> evtPending, params (IncidentState To, string Reason)[] incPath)
    {
        var incStart = Array.FindIndex(incPath, p => p.To == incData.State);
        for (var i = incStart + 1; i < incPath.Length; i++)
            Transition(incData, evtPending, incPath[i].To, incPath[i].Reason);
    }

    private bool TryHalt(Incident incData, List<PendingEvent> evtPending, string evtReason)
    {
        IncidentState? incTarget =
            IncidentTransitions.IsAllowed(incData.State, IncidentState.Escalated) ? IncidentState.Escalated
            : IncidentTransitions.IsAllowed(incData.State, IncidentState.NeedsHumanInvestigation) ? IncidentState.NeedsHumanInvestigation
            : null;

        if (incTarget is null)
        {
            LogCannotHalt(_orchLogger, incData.Key, incData.State.ToString(), evtReason);
            return false;
        }

        CloseInvestigation(incData, InvestigationStatus.Failed);
        Transition(incData, evtPending, incTarget.Value, evtReason);
        return true;
    }

    private async Task HaltAsync(Incident incData, List<PendingEvent> evtPending, string evtReason, CancellationToken ct)
    {
        TryHalt(incData, evtPending, evtReason);
        await CommitAsync(incData, evtPending, ct);
    }

    private async Task CommitAsync(Incident incData, List<PendingEvent> evtPending, CancellationToken ct)
    {
        await _incStore.SaveAsync(incData, ct);
        foreach (var evtItem in evtPending)
        {
            await _evtPublisher.PublishAsync(new IncidentEvent
            {
                IncidentId = incData.Id,
                Type = evtItem.Type,
                Payload = JsonSerializer.Serialize(evtItem.Payload),
                CreatedAt = _tsClock.UtcNow,
            }, ct);
        }

        evtPending.Clear();
    }

    private Task EnqueueRunAsync(Guid incId, DateTimeOffset? tsNotBefore, CancellationToken ct) =>
        _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incId, null, tsNotBefore, ct);

    private static void AddEvidence(Incident incData, List<PendingEvent> evtPending, EvidenceItem evtItem)
    {
        if (incData.Evidence.Any(e => e.Id == evtItem.Id)) return;
        incData.Evidence.Add(evtItem);
        evtPending.Add(new(IncidentEventTypes.EvidenceCollected, new
        {
            evidenceId = evtItem.Id,
            type = evtItem.Type.ToString(),
            source = Clip(evtItem.Source, evtTextMax),
            summary = Clip(evtItem.Content, evtSummaryMax),
        }));
    }

    private void AddFeedback(Incident incData, List<PendingEvent> evtPending, string evtSource, string evtToolCallId, object evtContent)
    {
        if (incData.Evidence.Any(e => e.ToolCallId == evtToolCallId)) return;
        AddEvidence(incData, evtPending, new EvidenceItem(
            Guid.NewGuid(), incData.Id, EvidenceType.Log, evtSource, evtToolCallId,
            JsonSerializer.Serialize(evtContent), _tsClock.UtcNow));
    }

    private static IEnumerable<Remediation> CodePatches(Incident incData) =>
        incData.Remediations.Where(r => r.Kind == RemediationKind.CodePatch);

    private static Remediation? LatestCodePatch(Incident incData) =>
        CodePatches(incData).OrderByDescending(r => r.Attempt).ThenByDescending(r => r.CreatedAt).FirstOrDefault();

    private static bool IsLatestCodePatch(Incident incData, Remediation remData) =>
        LatestCodePatch(incData)?.Id == remData.Id;

    private static string FixBranch(Incident incData) => FixBranches.For(incData.Key);

    private static string Clip(string? txtValue, int txtMax)
    {
        if (string.IsNullOrEmpty(txtValue)) return string.Empty;
        if (txtValue.Length <= txtMax) return txtValue;
        var txtCut = txtMax - 1;
        if (char.IsHighSurrogate(txtValue[txtCut - 1])) txtCut--;
        return string.Concat(txtValue.AsSpan(0, txtCut), "…");
    }

    private static string Tail(string? txtValue, int txtMax)
    {
        if (string.IsNullOrEmpty(txtValue)) return string.Empty;
        if (txtValue.Length <= txtMax) return txtValue;
        var txtStart = txtValue.Length - txtMax + 1;
        if (char.IsLowSurrogate(txtValue[txtStart])) txtStart++;
        return string.Concat("…", txtValue.AsSpan(txtStart));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} advancing from {State}")]
    private static partial void LogStep(ILogger logger, string key, string state);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Orchestrator: incident {Key} has nothing to do in {State}")]
    private static partial void LogNothingToDo(ILogger logger, string key, string state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} {Kind} decision {Decision}")]
    private static partial void LogApproval(ILogger logger, string key, string kind, string decision);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} approval of remediation {RemediationId} refused; status {Status} is not a passed validation")]
    private static partial void LogApprovalRefused(ILogger logger, string key, Guid remediationId, string status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} pipeline {Workflow}/{Job} {Status}/{Conclusion}")]
    private static partial void LogPipelineEvent(ILogger logger, string key, string workflow, string job, string status, string conclusion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} deployment {DeploymentId} recorded in {Environment} ({Type})")]
    private static partial void LogDeployment(ILogger logger, string key, Guid deploymentId, string environment, string type);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Orchestrator: deployment {DeploymentId} is not linked to an incident")]
    private static partial void LogDeploymentWithoutIncident(ILogger logger, Guid deploymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: remediation {RemediationId} was not found")]
    private static partial void LogUnknownRemediation(ILogger logger, Guid remediationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} ignored {Trigger} for superseded remediation {RemediationId}")]
    private static partial void LogStaleRemediation(ILogger logger, string key, Guid remediationId, string trigger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Orchestrator: incident {Key} ignored {Trigger} in state {State}")]
    private static partial void LogIgnored(ILogger logger, string key, string trigger, string state);

    [LoggerMessage(Level = LogLevel.Error, Message = "Orchestrator: incident {Key} is Approved but has no approved remediation")]
    private static partial void LogNoApprovedRemediation(ILogger logger, string key);

    [LoggerMessage(Level = LogLevel.Error, Message = "Orchestrator: incident {Key} has no {Environment} deployment to verify")]
    private static partial void LogNoDeployment(ILogger logger, string key, string environment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} recovery not confirmed ({Result}: {Reason}); waiting for a human rollback decision")]
    private static partial void LogRecoveryNotConfirmed(ILogger logger, string key, string result, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} pipeline {Workflow} ended {Conclusion} in {State}; handing over to a human")]
    private static partial void LogDeliveryFailed(ILogger logger, string key, string workflow, string conclusion, string state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: agent {Agent} threw")]
    private static partial void LogAgentError(ILogger logger, Exception ex, string agent);

    [LoggerMessage(Level = LogLevel.Error, Message = "Orchestrator: incident {Key} cannot be halted from {State}: {Reason}")]
    private static partial void LogCannotHalt(ILogger logger, string key, string state, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} escalated from {State}: {Reason}")]
    private static partial void LogEscalation(ILogger logger, string key, string state, string reason);
}
