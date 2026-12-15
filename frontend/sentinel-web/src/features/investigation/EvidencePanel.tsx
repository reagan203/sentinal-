import type { Evidence } from '@/api/generated/model'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { evidenceDetails, evidenceElementId, evidenceLabels, evidenceTitle, groupEvidence } from './evidence'

interface EvidencePanelProps {
  evidence: readonly Evidence[]
  selectedId: string | null
  onSelect: (id: string) => void
}

export default function EvidencePanel({ evidence, selectedId, onSelect }: EvidencePanelProps) {
  if (evidence.length === 0) return <p className="text-sm text-muted-foreground">No evidence collected yet.</p>

  return (
    <div className="space-y-6">
      {groupEvidence(evidence).map(({ type, items }) => (
        <section key={type} aria-labelledby={`evidence-group-${type}`}>
          <h3 id={`evidence-group-${type}`} className="mb-2 text-sm font-medium text-muted-foreground">
            {evidenceLabels[type]} ({items.length})
          </h3>
          <ul aria-labelledby={`evidence-group-${type}`} className="space-y-2">
            {items.map((item) => {
              const selected = item.id === selectedId
              return (
                <li
                  key={item.id}
                  className={cn('rounded-md border', selected && 'border-ring bg-accent ring-1 ring-ring')}
                >
                  <button
                    type="button"
                    id={evidenceElementId(item.id)}
                    aria-pressed={selected}
                    onClick={() => onSelect(item.id)}
                    className="w-full rounded-md p-3 text-left hover:bg-accent/60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  >
                    <span className="block text-sm [overflow-wrap:anywhere]">{evidenceTitle(item)}</span>
                    <span className="mt-1 block text-xs text-muted-foreground">
                      {item.source}, {formatDateTime(item.observedAt)}
                    </span>
                  </button>
                  {selected && evidenceDetails(item).length > 0 ? (
                    <dl className="space-y-2 border-t p-3 text-xs">
                      {evidenceDetails(item).map(([name, value]) => (
                        <div key={name}>
                          <dt className="text-muted-foreground">{name}</dt>
                          <dd className="max-h-48 overflow-y-auto whitespace-pre-wrap font-mono [overflow-wrap:anywhere]">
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
      ))}
    </div>
  )
}
