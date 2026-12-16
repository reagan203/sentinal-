import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef } from 'react'
import { invalidatePaths } from '@/lib/query-paths'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'

/** REST is the source of truth: an event that says something changed refetches it. */
export function useRefreshOnEvents(
  events: readonly IncidentEventEnvelope[],
  { incidentId, fixId }: { incidentId: string; fixId: string | undefined },
) {
  const queryClient = useQueryClient()
  const handled = useRef(new Set<number>())
  useEffect(() => {
    const prefixes = new Set<string>()
    for (const event of events) {
      if (handled.current.has(event.sequence)) continue
      handled.current.add(event.sequence)
      switch (event.type) {
        case 'PipelineStageChanged':
        case 'PullRequestOpened':
          if (fixId) prefixes.add(`/remediations/${fixId}/pipeline`)
          break
        case 'DeploymentRecorded':
          prefixes.add('/services/').add('/environments')
          break
        case 'DeploymentVerified':
          prefixes.add(`/deployments/${event.payload.deploymentId}`)
          break
        case 'ApprovalRequired':
        case 'ApprovalRecorded':
        case 'RollbackTriggered':
          if (incidentId) prefixes.add(`/incidents/${incidentId}/remediations`)
          break
      }
    }
    if (prefixes.size === 0) return
    void invalidatePaths(queryClient, ...prefixes)
  }, [events, incidentId, fixId, queryClient])
}
