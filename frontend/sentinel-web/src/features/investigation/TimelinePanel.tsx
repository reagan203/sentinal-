import { useLayoutEffect, useRef } from 'react'
import { formatTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { describeEvent, needsHuman, type Timeline } from './timeline'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'

function markerClass(event: IncidentEventEnvelope): string {
  if (event.type === 'IncidentEscalated') return 'bg-status-critical'
  if (event.type === 'IncidentStateChanged') {
    return needsHuman(event.payload.to) ? 'bg-status-critical' : 'bg-foreground'
  }
  if (event.type === 'IncidentResolved') return 'bg-status-healthy'
  return 'bg-muted-foreground'
}

export default function TimelinePanel({ events }: { events: Timeline }) {
  const list = useRef<HTMLOListElement>(null)
  const followsLatest = useRef(true)
  const lastSize = useRef('')

  // Follow new events, unless the user has scrolled up to read earlier ones.
  useLayoutEffect(() => {
    if (list.current && followsLatest.current) list.current.scrollTop = list.current.scrollHeight
  }, [events.length])

  if (events.length === 0) return <p className="text-sm text-muted-foreground">No events yet.</p>

  return (
    <ol
      ref={list}
      aria-label="Incident timeline"
      tabIndex={0}
      onScroll={({ currentTarget: element }) => {
        const size = `${element.clientWidth}x${element.clientHeight}`
        if (size !== lastSize.current && followsLatest.current) {
          // Resizing moves the scroll position too; that is not the user scrolling up.
          element.scrollTop = element.scrollHeight
        } else {
          followsLatest.current = element.scrollHeight - element.scrollTop - element.clientHeight < 24
        }
        lastSize.current = size
      }}
      className="max-h-96 overflow-y-auto rounded-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring lg:max-h-[40rem]"
    >
      {events.map((event) => {
        const { title, detail } = describeEvent(event)
        return (
          <li key={event.sequence} className="flex gap-3 pb-4 last:pb-0">
            <time dateTime={event.occurredAt} className="shrink-0 text-xs leading-5 tabular-nums text-muted-foreground">
              {formatTime(event.occurredAt)}
            </time>
            <span aria-hidden="true" className={cn('mt-1.5 size-2 shrink-0 rounded-full', markerClass(event))} />
            <div className="min-w-0">
              <p className="text-sm font-medium">{title}</p>
              {detail ? <p className="text-sm text-muted-foreground [overflow-wrap:anywhere]">{detail}</p> : null}
            </div>
          </li>
        )
      })}
    </ol>
  )
}
