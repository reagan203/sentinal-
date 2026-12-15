import { Badge } from '@/components/ui/badge'
import { FALLBACK_REFRESH_MS, type LiveStatus } from '@/realtime/app-incident-stream'

const liveLabels: Record<LiveStatus, string> = {
  connecting: 'Connecting to live updates…',
  live: 'Live updates on',
  unavailable: `Live updates unavailable, refreshing every ${FALLBACK_REFRESH_MS / 1000} s`,
}

/**
 * The live-update state. Nothing is drawn while updates flow normally; screen readers still hear
 * the state. Only a lost stream shows on screen, because then the page is polling and may be up
 * to 30 s behind.
 */
export function LiveIndicator({ status }: { status: LiveStatus }) {
  return (
    <span
      role="status"
      className={status === 'unavailable' ? 'text-xs font-medium text-status-degraded' : 'sr-only'}
    >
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
