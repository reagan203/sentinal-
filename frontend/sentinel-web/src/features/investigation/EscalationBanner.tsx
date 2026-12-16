import { TriangleAlert } from 'lucide-react'
import { formatDateTime } from '@/lib/format'
import { stateLabel } from '@/lib/incident-state'
import { splitLinks } from '@/lib/links'
import type { Escalation } from './timeline'

/** A failed deployment's reason names its run, on GitHub or the company's own server: the place to re-run it. */
function withLinks(text: string) {
  return splitLinks(text).map((part, index) =>
    part.href ? (
      <a key={index} href={part.href} target="_blank" rel="noopener noreferrer" className="underline underline-offset-4">
        {part.text}
      </a>
    ) : (
      part.text
    ),
  )
}

export default function EscalationBanner({ escalation }: { escalation: Escalation }) {
  const { state, reason, lastState, occurredAt } = escalation
  return (
    <div role="alert" className="flex gap-3 rounded-lg border border-status-critical/50 bg-status-critical/10 p-4">
      <TriangleAlert className="mt-0.5 size-5 shrink-0 text-status-critical" aria-hidden="true" />
      <div className="min-w-0 text-sm">
        <p className="font-semibold">
          {state === 'Escalated'
            ? 'Escalated: Sentinel has handed this incident to a human'
            : 'Sentinel needs a human to investigate'}
        </p>
        {reason ? <p className="mt-1 [overflow-wrap:anywhere]">{withLinks(reason)}</p> : null}
        {lastState && occurredAt ? (
          <p className="mt-1 text-muted-foreground">
            Stopped during: {stateLabel(lastState)}, {formatDateTime(occurredAt)}
          </p>
        ) : null}
      </div>
    </div>
  )
}
