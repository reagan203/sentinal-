import { ArrowDown, Pause, Play, SquareTerminal } from 'lucide-react'
import { useLayoutEffect, useRef, useState } from 'react'
import { formatTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { channelTag, logChannel, logFilters, matchesFilter, type LogChannel, type LogFilterId } from './log-channel'
import { describeEvent, type Timeline } from './timeline'

/** Tag colours come from index.css so each mode gets shades readable on its own console. */
const channelColour: Record<LogChannel, string> = {
  detect: 'text-[var(--term-detect)]',
  state: 'text-[var(--term-state)]',
  agent: 'text-[var(--term-agent)]',
  evidence: 'text-[var(--term-evidence)]',
  sandbox: 'text-[var(--term-sandbox)]',
  human: 'text-[var(--term-human)]',
  ship: 'text-[var(--term-ship)]',
  alert: 'text-[var(--term-alert)]',
  closed: 'text-[var(--term-closed)]',
}

/** Distance from the bottom, in px, that still counts as "at the latest line". */
const FOLLOW_SLACK_PX = 24

/**
 * The Case log as an in-app terminal (UI-07): a fixed-height console that tails the incident's
 * events in sequence order, so the page does not grow as events stream in.
 */
export default function TimelinePanel({ events }: { events: Timeline }) {
  const list = useRef<HTMLOListElement>(null)
  const lastSize = useRef('')
  const [filter, setFilter] = useState<LogFilterId>('all')
  const [following, setFollowing] = useState(true)
  const [seen, setSeen] = useState(0)

  const visible = events.filter((event) => matchesFilter(event, filter))
  const unseen = following ? 0 : Math.max(0, visible.length - seen)

  // Tail new lines, unless the user has scrolled up or paused to read earlier ones.
  useLayoutEffect(() => {
    if (list.current && following) list.current.scrollTop = list.current.scrollHeight
  }, [visible.length, following, filter])

  const pause = () => {
    setFollowing(false)
    setSeen(visible.length)
  }

  const jumpToLatest = () => {
    setFollowing(true)
    setSeen(visible.length)
  }

  return (
    <div className="overflow-hidden rounded-md border border-term-border bg-term-bg text-term-fg shadow-inner dark:shadow-none">
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-term-border px-3 py-2">
        <div className="flex min-w-0 items-center gap-2 font-mono text-xs text-term-dim">
          <SquareTerminal className="size-3.5 shrink-0 text-shift-accent" aria-hidden="true" />
          <span className="truncate">
            tail -f case.log <span aria-hidden="true">·</span> {visible.length}
            {filter === 'all' ? '' : ` of ${events.length}`} {events.length === 1 ? 'line' : 'lines'}
          </span>
        </div>
        <div className="flex items-center gap-1">
          <div role="group" aria-label="Filter case log" className="flex flex-wrap gap-1">
            {logFilters.map((item) => (
              <button
                key={item.id}
                type="button"
                aria-pressed={filter === item.id}
                onClick={() => setFilter(item.id)}
                className={cn(
                  'rounded px-2 py-0.5 font-mono text-[11px] transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-shift-accent',
                  filter === item.id ? 'bg-term-fg/15 text-term-fg' : 'text-term-dim hover:bg-term-fg/10 hover:text-term-fg',
                )}
              >
                {item.label}
              </button>
            ))}
          </div>
          <button
            type="button"
            onClick={following ? pause : jumpToLatest}
            aria-label={following ? 'Pause following new events' : 'Follow new events'}
            title={following ? 'Pause' : 'Follow'}
            className="ml-1 rounded p-1 text-term-dim transition-colors hover:bg-term-fg/10 hover:text-term-fg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-shift-accent"
          >
            {following ? <Pause className="size-3.5" aria-hidden="true" /> : <Play className="size-3.5" aria-hidden="true" />}
          </button>
        </div>
      </div>

      <div className="relative">
        {events.length === 0 ? (
          <div className="h-72 px-3 py-3 font-mono text-xs text-term-dim lg:h-[22rem]">
            <p>No events yet.</p>
            <p className="mt-1">
              <span className="text-shift-accent">$</span> waiting for the first report
              <span className="ml-0.5 inline-block w-1.5 animate-pulse bg-term-dim motion-reduce:animate-none">&nbsp;</span>
            </p>
          </div>
        ) : (
          <ol
            ref={list}
            aria-label="Incident timeline"
            tabIndex={0}
            onScroll={({ currentTarget: element }) => {
              const size = `${element.clientWidth}x${element.clientHeight}`
              const atBottom = element.scrollHeight - element.scrollTop - element.clientHeight < FOLLOW_SLACK_PX
              if (size !== lastSize.current && following) {
                // Resizing moves the scroll position too; that is not the user scrolling up.
                element.scrollTop = element.scrollHeight
              } else if (atBottom) {
                setFollowing(true)
                setSeen(visible.length)
              } else {
                setFollowing(false)
              }
              lastSize.current = size
            }}
            className="h-72 overflow-y-auto py-2 font-mono text-xs leading-5 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-shift-accent lg:h-[22rem]"
          >
            {visible.length === 0 ? (
              <li className="px-3 text-term-dim">No lines match this filter.</li>
            ) : null}
            {visible.map((event) => {
              const { title, detail } = describeEvent(event)
              const channel = logChannel(event)
              return (
                <li
                  key={event.sequence}
                  className={cn(
                    'grid grid-cols-[auto_auto_1fr] gap-x-3 px-3 hover:bg-term-fg/5',
                    channel === 'alert' && 'bg-status-critical/10',
                  )}
                >
                  <time dateTime={event.occurredAt} className="tabular-nums text-term-dim">
                    {formatTime(event.occurredAt)}
                  </time>
                  <span className={cn('w-[9ch] font-semibold', channelColour[channel])}>{channelTag[channel]}</span>
                  <span className="min-w-0 [overflow-wrap:anywhere]">
                    {title}
                    {detail ? <span className="text-term-dim"> · {detail}</span> : null}
                  </span>
                </li>
              )
            })}
          </ol>
        )}

        {unseen > 0 ? (
          <button
            type="button"
            onClick={jumpToLatest}
            className="absolute bottom-3 left-1/2 flex -translate-x-1/2 items-center gap-1.5 rounded-full border border-term-border bg-term-bg px-3 py-1 font-mono text-[11px] text-term-fg shadow-lg hover:border-shift-accent focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-shift-accent"
          >
            <ArrowDown className="size-3" aria-hidden="true" />
            {unseen} new {unseen === 1 ? 'line' : 'lines'}
          </button>
        ) : null}
      </div>
    </div>
  )
}
