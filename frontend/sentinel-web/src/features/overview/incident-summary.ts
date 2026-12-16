import { listIncidents } from '@/api/generated/incidents/incidents'
import type { IncidentState, IncidentSummary } from '@/api/generated/model'
import { isActive } from '@/lib/incident-state'
import type { IncidentEventOf } from '@/realtime/incident-stream'

export const allIncidentsQueryKey = ['overview', 'incidents'] as const
const PAGE_SIZE = 100

/** Reads every page of GET /incidents, so counts stay right beyond the 100-item page limit. */
export async function fetchAllIncidents(signal?: AbortSignal): Promise<IncidentSummary[]> {
  const first = await listIncidents({ page: 1, pageSize: PAGE_SIZE }, { signal })
  const pageCount = Math.ceil(first.total / PAGE_SIZE)
  const rest = await Promise.all(
    Array.from({ length: Math.max(0, pageCount - 1) }, (_, i) =>
      listIncidents({ page: i + 2, pageSize: PAGE_SIZE }, { signal }),
    ),
  )
  // An incident created between two page reads can push another onto both pages.
  const byId = new Map([first, ...rest].flatMap((page) => page.items).map((item) => [item.id, item]))
  return [...byId.values()]
}

export interface IncidentCounts {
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
