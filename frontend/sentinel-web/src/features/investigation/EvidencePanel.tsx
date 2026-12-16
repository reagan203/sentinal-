import {
  Activity,
  Code,
  FileText,
  GitCommitHorizontal,
  Rocket,
  Waypoints,
  type LucideIcon,
} from 'lucide-react'
import { useRef } from 'react'
import type { Evidence, EvidenceType } from '@/api/generated/model'
import { formatDateTime, formatTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { evidenceDetails, evidenceElementId, evidenceLabels, evidenceTitle, groupEvidence } from './evidence'

const typeIcons: Record<EvidenceType, LucideIcon> = {
  Metric: Activity,
  Log: FileText,
  Trace: Waypoints,
  Deployment: Rocket,
  Commit: GitCommitHorizontal,
  CodeRef: Code,
}

interface EvidencePanelProps {
  evidence: readonly Evidence[]
  selectedId: string | null
  onSelect: (id: string) => void
}

/**
 * The Evidence locker, kept compact (UI-07): one line per item, a capped height that scrolls inside
 * the card, sticky type headers, and chips that jump to a type. Selecting an item expands its content.
 */
export default function EvidencePanel({ evidence, selectedId, onSelect }: EvidencePanelProps) {
  const scroller = useRef<HTMLDivElement>(null)
  if (evidence.length === 0) return <p className="text-sm text-muted-foreground">No evidence collected yet.</p>

  const groups = groupEvidence(evidence)

  const jumpTo = (type: EvidenceType) => {
    const container = scroller.current
    const heading = container?.querySelector<HTMLElement>(`#evidence-group-${type}`)
    if (container && heading) container.scrollTo({ top: heading.offsetTop - container.offsetTop, behavior: 'smooth' })
  }

  return (
    <div>
      <div className="mb-3 flex flex-wrap gap-1.5" aria-label="Jump to evidence type" role="group">
        {groups.map(({ type, items }) => {
          const Icon = typeIcons[type]
          return (
            <button
              key={type}
              type="button"
              onClick={() => jumpTo(type)}
              className="flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs text-muted-foreground transition-colors hover:border-shift-accent hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <Icon className="size-3 text-shift-accent" aria-hidden="true" />
              {evidenceLabels[type]}
              <span className="tabular-nums text-foreground">{items.length}</span>
            </button>
          )
        })}
      </div>

      <div ref={scroller} className="relative max-h-[18rem] overflow-y-auto rounded-md border">
        {groups.map(({ type, items }) => {
          const Icon = typeIcons[type]
          return (
            <section key={type} aria-labelledby={`evidence-group-${type}`}>
              <h3
                id={`evidence-group-${type}`}
                className="sticky top-0 z-10 flex items-center gap-2 border-b bg-card/95 px-3 py-1.5 text-xs font-medium text-muted-foreground backdrop-blur"
              >
                <Icon className="size-3.5 text-shift-accent" aria-hidden="true" />
                {evidenceLabels[type]} ({items.length})
              </h3>
              <ul aria-labelledby={`evidence-group-${type}`} className="divide-y">
                {items.map((item) => {
                  const selected = item.id === selectedId
                  const details = selected ? evidenceDetails(item) : []
                  return (
                    <li
                      key={item.id}
                      className={cn('border-l-2 border-transparent', selected && 'border-ring bg-accent')}
                    >
                      <button
                        type="button"
                        id={evidenceElementId(item.id)}
                        aria-pressed={selected}
                        onClick={() => onSelect(item.id)}
                        title={`${item.source}, ${formatDateTime(item.observedAt)}`}
                        className="flex w-full items-baseline gap-3 px-3 py-2 text-left hover:bg-accent/60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
                      >
                        <span className={cn('min-w-0 flex-1 text-sm', !selected && 'truncate')}>
                          {evidenceTitle(item)}
                        </span>
                        <span className="shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground">
                          {formatTime(item.observedAt)}
                        </span>
                      </button>
                      {selected ? (
                        <dl className="space-y-2 px-3 pb-3 text-xs">
                          <div>
                            <dt className="text-muted-foreground">source</dt>
                            <dd className="font-mono [overflow-wrap:anywhere]">
                              {item.source}, {formatDateTime(item.observedAt)}
                            </dd>
                          </div>
                          {details.map(([name, value]) => (
                            <div key={name}>
                              <dt className="text-muted-foreground">{name}</dt>
                              <dd className="max-h-40 overflow-y-auto whitespace-pre-wrap rounded bg-muted/60 p-2 font-mono [overflow-wrap:anywhere]">
                                {value}
                              </dd>
                            </div>
                          ))}
                        </dl>
                      ) : null}
                    </li>
                  )
                })}
              </ul>
            </section>
          )
        })}
      </div>
    </div>
  )
}
