import { Badge } from '@/components/ui/badge'
import { REFRESH_MS } from '@/lib/refresh'
import type { LiveStatus } from '@/realtime/app-incident-stream'

const liveLabels: Record<LiveStatus, string> = {
  connecting: 'Connecting to live updates…',
  live: 'Live updates on',
  disconnected: `Live updates disconnected, refreshing every ${REFRESH_MS.fallback / 1000} s`,
  reconnecting: 'Reconnecting to live updates…',
  synced: 'Reconnected. Missed updates have been loaded.',
  unavailable: `Live updates unavailable, refreshing every ${REFRESH_MS.fallback / 1000} s`,
}

const visible: Partial<Record<LiveStatus, string>> = {
  disconnected: 'text-status-degraded',
  reconnecting: 'text-status-degraded',
  synced: 'text-muted-foreground',
  unavailable: 'text-status-degraded',
}

/**
 * The live-update state. Nothing is drawn while updates flow normally; screen readers still hear
 * the state. A lost or returning connection shows on screen, because the page may then be behind.
 * 'Live' is never claimed again after a drop: a reconnect shows 'synced' only once the missed
 * events are back.
 */
export function LiveIndicator({ status }: { status: LiveStatus }) {
  const tone = visible[status]
  return (
    <span role="status" className={tone ? `text-xs font-medium ${tone}` : 'sr-only'}>
      {liveLabels[status]}
    </span>
  )
}

/**
 * Marks a screen whose incident comes from the INC-1042 fixture replay (MSW). The SRS allows seeded
 * data only when it is labelled 'simulated' on screen, so this stays visible whenever mocks are on.
 */
export function SimulatedTag() {
  return (
    <Badge variant="secondary" title="Incident replayed from the INC-1042 fixture">
      Simulated
    </Badge>
  )
}
