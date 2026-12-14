import { useEffect, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import type { IncidentSummary } from '@/api/generated/model'
import { createIncidentStream } from '@/realtime/create-incident-stream'
import type { IncidentStream, Unsubscribe } from '@/realtime/incident-stream'
import { allIncidentsQueryKey, applyIncidentEvent } from './incident-summary'

export type LiveStatus = 'connecting' | 'live' | 'unavailable'
export type CreateStream = () => IncidentStream

export const FALLBACK_REFRESH_MS = 30_000

/** True when the app runs on MSW. The fake stream must never be mixed with a real backend. */
export function usingMockData(): boolean {
  return import.meta.env.DEV && import.meta.env.VITE_ENABLE_MSW === 'true'
}

/** Throws until the real SignalR stream exists; the dashboard then falls back to polling. */
const createDefaultStream: CreateStream = () => createIncidentStream(usingMockData() ? 'fake' : 'real')

/**
 * Keeps the cached incident list current from the hub's overview group, or by polling when there
 * is no stream. Set `enabled` once the list has loaded, so there is a list to apply events to.
 * Pass a stable `createStream`; a new function reconnects.
 */
export function useOverviewLiveUpdates(
  enabled: boolean,
  createStream: CreateStream = createDefaultStream,
): LiveStatus {
  const queryClient = useQueryClient()
  const [status, setStatus] = useState<LiveStatus>('connecting')

  useEffect(() => {
    if (!enabled) return
    let cancelled = false
    let stream: IncidentStream | undefined
    let pollTimer: ReturnType<typeof setInterval> | undefined
    const unsubscribers: Unsubscribe[] = []

    const refetch = () => void queryClient.invalidateQueries({ queryKey: allIncidentsQueryKey })
    const apply = (event: Parameters<typeof applyIncidentEvent>[1]) => {
      const current = queryClient.getQueryData<IncidentSummary[]>(allIncidentsQueryKey)
      const next = current ? applyIncidentEvent(current, event) : null
      if (next) queryClient.setQueryData(allIncidentsQueryKey, next)
      // Refetch for an unknown incident, or when a response already on its way may predate this event.
      if (!next || queryClient.isFetching({ queryKey: allIncidentsQueryKey }) > 0) refetch()
    }

    async function connect() {
      try {
        stream = createStream()
        unsubscribers.push(
          stream.on('IncidentDetected', apply),
          stream.on('IncidentStateChanged', apply),
          stream.on('IncidentResolved', apply),
          // The payload does not say what the new state is, so read it from the API.
          stream.on('IncidentEscalated', refetch),
          stream.onReconnected(refetch),
        )
        await stream.start()
        if (cancelled) return
        await stream.joinOverview()
        if (cancelled) return
        setStatus('live')
        // Covers anything that happened between loading the list and joining the group.
        refetch()
      } catch {
        if (cancelled) return
        setStatus('unavailable')
        pollTimer = setInterval(refetch, FALLBACK_REFRESH_MS)
      }
    }
    void connect()

    return () => {
      cancelled = true
      clearInterval(pollTimer)
      for (const unsubscribe of unsubscribers) unsubscribe()
      // stop() also leaves the overview group. If it fails there is nothing left to clean up.
      stream?.stop().catch(() => undefined)
    }
  }, [enabled, createStream, queryClient])

  return status
}
