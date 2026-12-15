import { useEffect, useMemo, useReducer, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import {
  getGetIncidentEvidenceQueryKey,
  getGetIncidentFindingsQueryKey,
  getGetIncidentQueryKey,
  useGetIncidentTimeline,
} from '@/api/generated/incidents/incidents'
import {
  createAppIncidentStream,
  FALLBACK_REFRESH_MS,
  type CreateStream,
  type LiveStatus,
} from '@/realtime/app-incident-stream'
import { safeParseIncidentEvent, type IncidentEventEnvelope } from '@/realtime/events.schema'
import type { IncidentStream, Unsubscribe } from '@/realtime/incident-stream'
import { timelineReducer } from './timeline'

/**
 * The incident's events, oldest first, and refetches the incident, evidence and findings when an
 * event says they changed.
 *
 * The stream fills gaps and reads earlier events from the timeline API itself. Without a stream,
 * the same API is polled, as it is after a reconnect that could not read back the missed events. `idOrKey` is the id used for REST calls; `incidentId` is the UUID the
 * hub needs, known once the incident has loaded. Pass a stable `createStream`.
 */
export function useIncidentTimeline(
  idOrKey: string,
  incidentId: string | undefined,
  createStream: CreateStream = createAppIncidentStream,
) {
  const queryClient = useQueryClient()
  const [streamed, addEvents] = useReducer(timelineReducer, [])
  const [status, setStatus] = useState<LiveStatus>('connecting')

  useEffect(() => {
    if (incidentId === undefined) return
    let cancelled = false
    let stream: IncidentStream | undefined
    let pollTimer: ReturnType<typeof setInterval> | undefined
    const unsubscribers: Unsubscribe[] = []

    const incidentKey = getGetIncidentQueryKey(idOrKey)
    const evidenceKey = getGetIncidentEvidenceQueryKey(idOrKey)
    const findingsKey = getGetIncidentFindingsQueryKey(idOrKey)

    // Events arrive in bursts when history is read, so refetches are combined.
    const stale = new Set<readonly unknown[]>()
    const refetch = (...keys: (readonly unknown[])[]) => {
      if (stale.size === 0) queueMicrotask(flush)
      for (const key of keys) stale.add(key)
    }
    function flush() {
      const keys = [...stale]
      stale.clear()
      if (cancelled) return
      for (const queryKey of keys) {
        // Invalidating does not restart a first load, whose response may predate the event.
        void queryClient.cancelQueries({ queryKey }).then(() => queryClient.invalidateQueries({ queryKey }))
      }
    }
    const isCached = (queryKey: readonly unknown[], id: string) =>
      queryClient.getQueryData<{ id: string }[]>(queryKey)?.some((item) => item.id === id) ?? false

    function handle(event: IncidentEventEnvelope) {
      addEvents([event])
      if (event.type === 'EvidenceCollected' && !isCached(evidenceKey, event.payload.evidenceId)) refetch(evidenceKey)
      if (event.type === 'FindingCreated' && !isCached(findingsKey, event.payload.findingId)) refetch(findingsKey)
      if (event.type === 'IncidentResolved') refetch(incidentKey)
    }

    const startPolling = () => {
      setStatus('unavailable')
      pollTimer ??= setInterval(() => refetch(incidentKey, evidenceKey, findingsKey), FALLBACK_REFRESH_MS)
    }
    const stopPolling = () => {
      clearInterval(pollTimer)
      pollTimer = undefined
    }

    async function connect(id: string) {
      try {
        stream = createStream()
        unsubscribers.push(
          stream.onAny(handle),
          stream.onConnectionChange((state) => {
            if (cancelled) return
            if (state === 'disconnected') setStatus('disconnected')
            if (state === 'reconnecting') setStatus('reconnecting')
          }),
          // The stream has rejoined the group and applied the missed events before this runs.
          stream.onReconnected(({ recovered }) => {
            if (cancelled) return
            refetch(incidentKey, evidenceKey, findingsKey)
            if (recovered) {
              stopPolling()
              setStatus('synced')
            } else startPolling()
          }),
        )
        await stream.start()
        if (cancelled) return
        await stream.joinIncident(id)
        if (!cancelled) setStatus('live')
      } catch {
        if (!cancelled) startPolling()
      }
    }
    void connect(incidentId)

    return () => {
      cancelled = true
      clearInterval(pollTimer)
      for (const unsubscribe of unsubscribers) unsubscribe()
      // stop() also leaves the incident group. If it fails there is nothing left to clean up.
      stream?.stop().catch(() => undefined)
    }
  }, [idOrKey, incidentId, createStream, queryClient])

  const polled = useGetIncidentTimeline(idOrKey, undefined, {
    query: { enabled: status === 'unavailable', refetchInterval: FALLBACK_REFRESH_MS },
  })

  const { events, unreadable } = useMemo(() => {
    const parsed = (polled.data ?? []).map(safeParseIncidentEvent)
    const valid = parsed.flatMap((result) => (result.success ? [result.data] : []))
    return { events: timelineReducer(streamed, valid), unreadable: parsed.length - valid.length }
  }, [streamed, polled.data])

  return { events, unreadable, status, polled }
}
