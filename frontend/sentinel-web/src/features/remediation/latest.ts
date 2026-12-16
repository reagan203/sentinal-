import { getIncidentRemediations, listIncidents } from '@/api/generated/incidents/incidents'
import type { Remediation } from '@/api/generated/model'
import { isActive } from '@/lib/incident-state'

/** How many of the newest incidents the sidebar link looks through for a fix. */
export const LATEST_SEARCH_INCIDENTS = 20

/**
 * The fix to show for one incident: its highest attempt (the only one that can still be decided).
 * Rollbacks are remediations too, but they have no diff or sandbox run; Deployments shows those.
 */
export function latestRemediation(remediations: readonly Remediation[]): Remediation | undefined {
  return remediations.filter((r) => r.kind === 'CodePatch').reduce<Remediation | undefined>((best, candidate) => {
    if (!best || candidate.attempt > best.attempt) return candidate
    return candidate.attempt === best.attempt && candidate.createdAt > best.createdAt ? candidate : best
  }, undefined)
}

/**
 * The fix the sidebar's Remediation link opens: the latest attempt of the newest incident that has
 * one, open incidents first. There is no "latest remediation" endpoint, so this walks the newest
 * incidents (the list is already newest first) and stops at the first with a fix. Null when none has.
 */
export async function findLatestRemediation(signal?: AbortSignal): Promise<Remediation | null> {
  const page = await listIncidents({ pageSize: LATEST_SEARCH_INCIDENTS }, { signal })
  const open = page.items.filter((incident) => isActive(incident.state))
  const closed = page.items.filter((incident) => !isActive(incident.state))
  for (const incident of [...open, ...closed]) {
    const fix = latestRemediation(await getIncidentRemediations(incident.key, { signal }))
    if (fix) return fix
  }
  return null
}
