import type { IncidentState } from '@/api/generated/model'
import { formatPercent } from '@/lib/format'
import { stateLabel } from '@/lib/incident-state'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'

export type Timeline = readonly IncidentEventEnvelope[]

/** Adds events, ignoring sequences already present, and keeps the timeline in sequence order. */
export function timelineReducer(timeline: Timeline, incoming: Timeline): Timeline {
  const bySequence = new Map(timeline.map((event) => [event.sequence, event]))
  for (const event of incoming) if (!bySequence.has(event.sequence)) bySequence.set(event.sequence, event)
  if (bySequence.size === timeline.length) return timeline
  return [...bySequence.values()].sort((a, b) => a.sequence - b.sequence)
}

export interface Escalation {
  state: 'NeedsHumanInvestigation' | 'Escalated'
  reason: string | null
  lastState: IncidentState | null
  occurredAt: string | null
}

export function needsHuman(state: IncidentState): state is Escalation['state'] {
  return state === 'NeedsHumanInvestigation' || state === 'Escalated'
}

/**
 * Status and escalation according to the timeline; `state` is null when no event says.
 *
 * The backend sends IncidentEscalated only when entering Escalated, right after the state change.
 * Entering NeedsHumanInvestigation is a state change alone, so the reason is read from either.
 */
export function replayStatus(timeline: Timeline): { state: IncidentState | null; escalation: Escalation | null } {
  let state: IncidentState | null = null
  let escalation: Escalation | null = null
  for (const event of timeline) {
    switch (event.type) {
      case 'IncidentDetected':
        state = 'Detected'
        break
      case 'IncidentStateChanged':
        state = event.payload.to
        escalation = needsHuman(state)
          ? {
              state,
              reason: event.payload.reason ?? null,
              lastState: event.payload.from,
              occurredAt: event.occurredAt,
            }
          : null
        break
      case 'IncidentEscalated':
        state = 'Escalated'
        escalation = { state, ...event.payload, occurredAt: event.occurredAt }
        break
      case 'IncidentResolved':
        state = 'Resolved'
        escalation = null
        break
    }
  }
  return { state, escalation }
}

const seconds = (ms: number) => `${(ms / 1000).toFixed(1)} s`

/** Title and optional detail for one timeline entry. */
export function describeEvent(event: IncidentEventEnvelope): { title: string; detail?: string } {
  switch (event.type) {
    case 'IncidentDetected':
      return { title: 'Incident detected', detail: event.payload.rule }
    case 'IncidentStateChanged':
      return { title: `Status: ${stateLabel(event.payload.to)}`, detail: event.payload.reason ?? undefined }
    case 'InvestigationStarted':
      return { title: 'Investigation started' }
    case 'AgentStarted':
      return { title: `${event.payload.agent} agent started` }
    case 'AgentCompleted':
      return {
        title: `${event.payload.agent} agent ${event.payload.succeeded ? 'completed' : 'failed'}`,
        detail: `${event.payload.summary} (${seconds(event.payload.durationMs)})`,
      }
    case 'EvidenceCollected':
      return { title: `${event.payload.type} evidence collected`, detail: event.payload.summary }
    case 'FindingCreated': {
      const titles = { Hypothesis: 'Hypothesis', RootCause: 'Root cause', CodeLocation: 'Code location' }
      return {
        title: `${titles[event.payload.kind]} (${formatPercent(event.payload.confidence, 0)} confidence)`,
        detail: event.payload.summary ?? event.payload.description,
      }
    }
    case 'RemediationGenerated':
      return {
        title: 'Fix generated',
        detail: `${event.payload.linesChanged} lines changed in ${event.payload.filesChanged.join(', ')}`,
      }
    case 'ValidationCompleted':
      return {
        title: `Sandbox validation: ${event.payload.outcome.toLowerCase()}`,
        detail: `${event.payload.passed} tests passed, ${event.payload.failed} failed`,
      }
    case 'ApprovalRequired':
      return { title: event.payload.rollbackId ? 'Rollback approval required' : 'Fix approval required' }
    case 'ApprovalRecorded':
      return {
        title: `Approval decision: ${event.payload.decision.toLowerCase()}`,
        detail: event.payload.reason ?? undefined,
      }
    case 'PullRequestOpened':
      return { title: `Pull request #${event.payload.number} opened`, detail: event.payload.branch }
    case 'PipelineStageChanged': {
      const { workflow, job, status, conclusion } = event.payload
      return { title: `Pipeline ${workflow}${job ? `, ${job}` : ''}`, detail: conclusion ?? status }
    }
    case 'DeploymentRecorded':
      return { title: `Version ${event.payload.version} deployed to ${event.payload.environment}` }
    case 'DeploymentVerified':
      return { title: `Deployment verification: ${event.payload.result.toLowerCase()}` }
    case 'RollbackTriggered':
      return { title: `Rollback to ${event.payload.targetVersion} triggered` }
    case 'IncidentEscalated':
      return { title: 'Escalated to a human', detail: event.payload.reason }
    case 'IncidentResolved':
      return { title: 'Incident resolved' }
  }
}
