import { IncidentState } from '@/api/generated/model'

/** How many of the newest incidents a screen looks through for "the latest" one or its fix. */
export const LATEST_SEARCH_INCIDENTS = 20

/** Same definition as the backend's open-incidents metric: anything not Resolved or Closed. */
export function isActive(state: IncidentState): boolean {
  return state !== 'Resolved' && state !== 'Closed'
}

/** The questions people ask of the incident list, as sets of states. Overview's tiles and History share them. */
export const statusGroups = {
  active: { label: 'Active', states: IncidentState.options.filter(isActive) },
  awaiting: { label: 'Awaiting approval (all)', states: ['AwaitingApproval', 'AwaitingProductionApproval'] },
  human: { label: 'Needs a person', states: ['NeedsHumanInvestigation', 'Escalated'] },
  finished: { label: 'Resolved or closed', states: ['Resolved', 'Closed'] },
} as const satisfies Record<string, { label: string; states: readonly IncidentState[] }>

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
