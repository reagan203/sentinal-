import { listIncidents } from '@/api/generated/incidents/incidents'
import type { IncidentSummary } from '@/api/generated/model'
import { isActive, LATEST_SEARCH_INCIDENTS } from '@/lib/incident-state'

/**
 * The incident the sidebar's Investigation link opens: the newest open one, else the newest of all.
 * The list is already newest first. Null when Sentinel has not opened any incident.
 */
export async function findLatestIncident(signal?: AbortSignal): Promise<IncidentSummary | null> {
  const { items } = await listIncidents({ pageSize: LATEST_SEARCH_INCIDENTS }, { signal })
  return items.find((incident) => isActive(incident.state)) ?? items[0] ?? null
}
