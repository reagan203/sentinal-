import { listIncidents } from '@/api/generated/incidents/incidents'
import {
  listIncidentsParamsPageSizeMax as PAGE_SIZE,
  type IncidentState,
  type IncidentSummary,
} from '@/api/generated/model'
import { fetchAllPages } from '@/lib/all-pages'
import { isActive } from '@/lib/incident-state'
import type { IncidentEventOf } from '@/realtime/incident-stream'

export const allIncidentsQueryKey = ['overview', 'incidents'] as const

/** Every incident, so the counts stay right beyond one page. */
export function fetchAllIncidents(signal?: AbortSignal): Promise<IncidentSummary[]> {
  return fetchAllPages((page) => listIncidents({ page, pageSize: PAGE_SIZE }, { signal }))
}

interface IncidentCounts {
  active: number
  criticalActive: number
  awaitingApproval: number
  resolved: number
  /** States that have at least one incident, most common first. */
  byState: { state: IncidentState; count: number }[]
}

export function summariseIncidents(incidents: readonly IncidentSummary[]): IncidentCounts {
  const counts = new Map<IncidentState, number>()
  for (const { state } of incidents) counts.set(state, (counts.get(state) ?? 0) + 1)
  const active = incidents.filter((incident) => isActive(incident.state))
  return {
    active: active.length,
    criticalActive: active.filter((incident) => incident.severity === 'Critical').length,
    awaitingApproval: (counts.get('AwaitingApproval') ?? 0) + (counts.get('AwaitingProductionApproval') ?? 0),
    resolved: incidents.length - active.length,
    byState: [...counts]
      .map(([state, count]) => ({ state, count }))
      .sort((a, b) => b.count - a.count || a.state.localeCompare(b.state)),
  }
}

type StateEvent =
  | IncidentEventOf<'IncidentDetected'>
  | IncidentEventOf<'IncidentStateChanged'>
  | IncidentEventOf<'IncidentResolved'>

/** Applies an event to the cached list. Returns null when the incident is unknown: refetch then. */
export function applyIncidentEvent(
  incidents: readonly IncidentSummary[],
  event: StateEvent,
): IncidentSummary[] | null {
  if (!incidents.some((incident) => incident.id === event.incidentId)) return null
  return incidents.map((incident): IncidentSummary => {
    if (incident.id !== event.incidentId) return incident
    switch (event.type) {
      case 'IncidentDetected':
        return { ...incident, state: 'Detected', severity: event.payload.severity, resolvedAt: null }
      case 'IncidentStateChanged':
        return { ...incident, state: event.payload.to }
      case 'IncidentResolved':
        return { ...incident, state: 'Resolved', resolvedAt: event.payload.resolvedAt }
    }
  })
}
