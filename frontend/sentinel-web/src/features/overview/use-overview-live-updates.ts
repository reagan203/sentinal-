import { useEffect, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { getGetIncidentOverviewQueryKey } from '@/api/generated/incidents/incidents'
import type { IncidentOverview } from '@/api/generated/model'
import {
  createAppIncidentStream,
  type CreateStream,
  type LiveStatus,
} from '@/realtime/app-incident-stream'
import type { ConnectionState, IncidentStream, Unsubscribe } from '@/realtime/incident-stream'
import { invalidatePaths } from '@/lib/query-paths'
import { REFRESH_MS } from '@/lib/refresh'
import { applyIncidentEvent } from './incident-summary'

const overviewKey = getGetIncidentOverviewQueryKey()

/**
 * Keeps the cached incident overview current from the hub's overview group, or by polling when there
 * is no stream. Set `enabled` once it has loaded, so there is something to apply events to.
 * Pass a stable `createStream`; a new function reconnects.
 */
export function useOverviewLiveUpdates(
  enabled: boolean,
  createStream: CreateStream = createAppIncidentStream,
): LiveStatus {
  const queryClient = useQueryClient()
  const [status, setStatus] = useState<LiveStatus>('connecting')

  useEffect(() => {
    if (!enabled) return
    let cancelled = false
    let stream: IncidentStream | undefined
    let pollTimer: ReturnType<typeof setInterval> | undefined
    const unsubscribers: Unsubscribe[] = []

    const refetch = () => void queryClient.invalidateQueries({ queryKey: overviewKey })
    // The overview group carries incident events only, so after a drop the service and environment
    // panels are re-read too: their health may have changed while no events could arrive.
    const refetchAll = () => {
      refetch()
      void invalidatePaths(queryClient, '/environments', '/services/')
    }
    const poll = () => {
      pollTimer ??= setInterval(() => {
        // Still disconnected a whole interval later: say the screen is polling (SignalR may have given up).
        setStatus((current) => (current === 'disconnected' ? 'unavailable' : current))
        refetch()
      }, REFRESH_MS.fallback)
    }
    const startPolling = () => {
      setStatus('unavailable')
      poll()
    }
    const apply = (event: Parameters<typeof applyIncidentEvent>[1]) => {
      const current = queryClient.getQueryData<IncidentOverview>(overviewKey)
      const next = current ? applyIncidentEvent(current, event) : null
      if (next) queryClient.setQueryData(overviewKey, next)
      // Refetch for an incident that is not in the overview, or when a response already on its way may predate this event.
      if (!next || queryClient.isFetching({ queryKey: overviewKey }) > 0) refetch()
    }

    // The stream's last reported state, and whether this screen has been live at all.
    let link: ConnectionState = 'connected'
    let everLive = false

    async function connect() {
      try {
        stream = createStream()
        unsubscribers.push(
          stream.on('IncidentDetected', apply),
          stream.on('IncidentStateChanged', apply),
          stream.on('IncidentResolved', apply),
          // The payload does not say what the new state is, so read it from the API.
          stream.on('IncidentEscalated', refetch),
          stream.onConnectionChange((state) => {
            link = state
            if (cancelled) return
            // The hub may not come back (SignalR gives up after its retries), so poll meanwhile.
            if (state === 'disconnected') {
              setStatus('disconnected')
              poll()
            }
            if (state === 'reconnecting') setStatus('reconnecting')
          }),
          stream.onReconnected(({ recovered }) => {
            if (cancelled) return
            refetchAll()
            if (recovered) {
              // The first connection only came up after retries: that is plain live, not a resync.
              const first = !everLive
              everLive = true
              clearInterval(pollTimer)
              pollTimer = undefined
              setStatus(first ? 'live' : 'synced')
            } else startPolling()
          }),
        )
        await stream.start()
        if (cancelled) return
        await stream.joinOverview()
        if (cancelled) return
        // Still retrying the first connection: the join is held, and onReconnected reports live.
        if (link === 'connected') {
          everLive = true
          setStatus('live')
        }
        // Covers anything that happened between loading the overview and joining the group.
        refetch()
      } catch {
        if (!cancelled) startPolling()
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
