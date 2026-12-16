import type { IncidentEventEnvelope } from '@/realtime/events.schema'
import { needsHuman } from './timeline'

/** Which part of the precinct an event came from; drives the terminal tag and filters (UI-07). */
export type LogChannel = 'detect' | 'state' | 'agent' | 'evidence' | 'sandbox' | 'human' | 'ship' | 'alert' | 'closed'

export function logChannel(event: IncidentEventEnvelope): LogChannel {
  switch (event.type) {
    case 'IncidentDetected':
      return 'detect'
    case 'IncidentStateChanged':
      return needsHuman(event.payload.to) ? 'alert' : 'state'
    case 'InvestigationStarted':
    case 'AgentStarted':
    case 'AgentCompleted':
    case 'FindingCreated':
    case 'RemediationGenerated':
      return 'agent'
    case 'EvidenceCollected':
      return 'evidence'
    case 'ValidationCompleted':
      return 'sandbox'
    case 'ApprovalRequired':
    case 'ApprovalRecorded':
      return 'human'
    case 'PullRequestOpened':
    case 'PipelineStageChanged':
    case 'DeploymentRecorded':
    case 'DeploymentVerified':
    case 'RollbackTriggered':
      return 'ship'
    case 'IncidentEscalated':
      return 'alert'
    case 'IncidentResolved':
      return 'closed'
  }
}

/** Fixed-width tag printed in the terminal, e.g. 'AGENT'. */
export const channelTag: Record<LogChannel, string> = {
  detect: 'DETECT',
  state: 'STATE',
  agent: 'AGENT',
  evidence: 'EVIDENCE',
  sandbox: 'SANDBOX',
  human: 'HUMAN',
  ship: 'SHIP',
  alert: 'ALERT',
  closed: 'CLOSED',
}

/** Filter chips shown above the terminal; each covers one or more channels. */
export const logFilters = [
  { id: 'all', label: 'All', channels: null },
  { id: 'agent', label: 'Agent', channels: ['agent', 'sandbox'] },
  { id: 'evidence', label: 'Evidence', channels: ['evidence'] },
  { id: 'state', label: 'State', channels: ['detect', 'state', 'alert', 'closed'] },
  { id: 'ship', label: 'Human & ship', channels: ['human', 'ship'] },
] as const satisfies ReadonlyArray<{ id: string; label: string; channels: readonly LogChannel[] | null }>

export type LogFilterId = (typeof logFilters)[number]['id']

export function matchesFilter(event: IncidentEventEnvelope, filter: LogFilterId): boolean {
  const spec = logFilters.find((item) => item.id === filter)
  if (!spec?.channels) return true
  return (spec.channels as readonly LogChannel[]).includes(logChannel(event))
}
