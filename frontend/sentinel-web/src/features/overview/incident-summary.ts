import type { IncidentCount, IncidentOverview, IncidentState, IncidentSummary } from '@/api/generated/model'
import { isActive, statusGroups } from '@/lib/incident-state'
import type { IncidentEventOf } from '@/realtime/incident-stream'

interface IncidentCounts {
  total: number
  active: number
  criticalActive: number
  awaitingApproval: number
  resolved: number
  /** States that have at least one incident, most common first. */
  byState: { state: IncidentState; count: number }[]
}

const awaitingStates: readonly IncidentState[] = statusGroups.awaiting.states

const sum = (counts: readonly IncidentCount[]) => counts.reduce((total, { count }) => total + count, 0)

export function summariseCounts(counts: readonly IncidentCount[]): IncidentCounts {
  const byState = new Map<IncidentState, number>()
  for (const { state, count } of counts) byState.set(state, (byState.get(state) ?? 0) + count)
  const active = counts.filter(({ state }) => isActive(state))
  const total = sum(counts)
  return {
    total,
    active: sum(active),
    criticalActive: sum(active.filter(({ severity }) => severity === 'Critical')),
    awaitingApproval: sum(counts.filter(({ state }) => awaitingStates.includes(state))),
    resolved: total - sum(active),
    byState: [...byState]
      .map(([state, count]) => ({ state, count }))
      .sort((a, b) => b.count - a.count || a.state.localeCompare(b.state)),
  }
}

type StateEvent =
  | IncidentEventOf<'IncidentDetected'>
  | IncidentEventOf<'IncidentStateChanged'>
  | IncidentEventOf<'IncidentResolved'>

function applyTo(incident: IncidentSummary, event: StateEvent): IncidentSummary {
  switch (event.type) {
    case 'IncidentDetected':
      return { ...incident, state: 'Detected', severity: event.payload.severity, resolvedAt: null }
    case 'IncidentStateChanged':
      return { ...incident, state: event.payload.to }
    case 'IncidentResolved':
      return { ...incident, state: 'Resolved', resolvedAt: event.payload.resolvedAt }
  }
}

/** Takes one incident out of the group it was counted in and adds it to the group it is in now. */
function recount(counts: readonly IncidentCount[], before: IncidentSummary, after: IncidentSummary): IncidentCount[] {
  const isIn = (incident: IncidentSummary) => (group: IncidentCount) =>
    group.state === incident.state && group.severity === incident.severity
  const next = counts.map((group) => (isIn(before)(group) ? { ...group, count: group.count - 1 } : group))
  const target = next.findIndex(isIn(after))
  if (target >= 0) next[target] = { ...next[target], count: next[target].count + 1 }
  else next.push({ state: after.state, severity: after.severity, count: 1 })
  return next.filter(({ count }) => count > 0)
}

/**
 * Applies an event to the cached overview. Returns null when the incident is not one of the newest:
 * its old state is not known here, so the counts have to be read again.
 */
export function applyIncidentEvent(overview: IncidentOverview, event: StateEvent): IncidentOverview | null {
  const before = overview.recent.find((incident) => incident.id === event.incidentId)
  if (!before) return null
  const after = applyTo(before, event)
  return {
    counts: recount(overview.counts, before, after),
    recent: overview.recent.map((incident) => (incident === before ? after : incident)),
  }
}
