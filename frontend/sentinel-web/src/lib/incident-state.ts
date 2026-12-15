import type { IncidentState } from '@/api/generated/model'

/** Same definition as the backend's open-incidents metric: anything not Resolved or Closed. */
export function isActive(state: IncidentState): boolean {
  return state !== 'Resolved' && state !== 'Closed'
}

/** 'AwaitingApproval' -> 'Awaiting approval', 'CIRunning' -> 'CI running'. */
export function stateLabel(state: IncidentState): string {
  const words = state
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/([A-Z])([A-Z][a-z])/g, '$1 $2')
    .split(' ')
  return words.map((word, i) => (i === 0 ? word : word.toLowerCase())).join(' ')
}

const problemStates: ReadonlySet<IncidentState> = new Set<IncidentState>([
  'NeedsHumanInvestigation',
  'Escalated',
  'ValidationFailed',
  'Rejected',
  'CIFailed',
  'StagingRegression',
])

export function stateTone(state: IncidentState): 'healthy' | 'degraded' | 'critical' {
  if (!isActive(state)) return 'healthy'
  return problemStates.has(state) ? 'critical' : 'degraded'
}
