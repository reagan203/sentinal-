import type { Evidence } from '@/api/generated/model'
import { formatPercent } from '@/lib/format'
import { cn } from '@/lib/utils'
import { evidenceTitle } from './evidence'
import { rankByConfidence, type ScoredFinding } from './findings'

interface FindingsPanelProps {
  findings: readonly ScoredFinding[]
  evidence: readonly Evidence[]
  selectedEvidenceId: string | null
  onSelectEvidence: (id: string) => void
}

const conclusionTitles = { RootCause: 'Root cause', CodeLocation: 'Code location' } as const

export default function FindingsPanel({ findings, ...chips }: FindingsPanelProps) {
  const hypotheses = rankByConfidence(findings.filter((finding) => finding.kind === 'Hypothesis'))
  const conclusions = findings.filter((finding) => finding.kind !== 'Hypothesis')

  return (
    <div className="space-y-6">
      {conclusions.map((finding) => (
        <section key={finding.id} aria-label={conclusionTitles[finding.kind as keyof typeof conclusionTitles]}>
          <h3 className="mb-2 text-sm font-medium text-muted-foreground">
            {conclusionTitles[finding.kind as keyof typeof conclusionTitles]}
          </h3>
          <FindingBody finding={finding} {...chips} />
        </section>
      ))}
      <section aria-labelledby="hypotheses-heading">
        <h3 id="hypotheses-heading" className="mb-2 text-sm font-medium text-muted-foreground">
          Ranked hypotheses
        </h3>
        {hypotheses.length === 0 ? (
          <p className="text-sm text-muted-foreground">No hypotheses yet.</p>
        ) : (
          <ol aria-labelledby="hypotheses-heading" className="space-y-3">
            {hypotheses.map((finding) => (
              <li key={finding.id} className="rounded-md border p-3">
                <FindingBody finding={finding} {...chips} />
              </li>
            ))}
          </ol>
        )}
      </section>
    </div>
  )
}

function FindingBody({
  finding,
  evidence,
  selectedEvidenceId,
  onSelectEvidence,
}: Omit<FindingsPanelProps, 'findings'> & { finding: ScoredFinding }) {
  const { confidence } = finding
  return (
    <>
      <p className="text-sm font-medium [overflow-wrap:anywhere]">{finding.description}</p>
      {typeof confidence === 'number' ? (
        <div className="mt-2 flex items-center gap-3">
          <div
            role="meter"
            aria-label="Confidence"
            aria-valuemin={0}
            aria-valuemax={100}
            aria-valuenow={Math.round(confidence * 100)}
            aria-valuetext={formatPercent(confidence, 0)}
            className="h-1.5 flex-1 rounded-full bg-muted"
          >
            <div className="h-full rounded-full bg-ring" style={{ width: `${confidence * 100}%` }} />
          </div>
          <span className="text-xs tabular-nums text-muted-foreground">
            {formatPercent(confidence, 0)} confidence
          </span>
        </div>
      ) : (
        <p className="mt-2 text-xs text-muted-foreground">Confidence not available</p>
      )}
      {finding.disproof ? (
        <p className="mt-2 text-sm text-muted-foreground">Would be disproved if: {finding.disproof}</p>
      ) : null}
      {finding.evidenceIds.length > 0 ? (
        <ul aria-label="Supporting evidence" className="mt-3 flex flex-wrap gap-2">
          {finding.evidenceIds.map((id) => {
            const item = evidence.find((candidate) => candidate.id === id)
            const selected = id === selectedEvidenceId
            return (
              <li key={id} className="max-w-full">
                <button
                  type="button"
                  disabled={!item}
                  aria-pressed={selected}
                  title={item ? evidenceTitle(item) : undefined}
                  onClick={() => onSelectEvidence(id)}
                  className={cn(
                    'block max-w-full truncate rounded-md border px-2 py-1 text-left text-xs sm:max-w-64',
                    'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
                    'enabled:hover:bg-accent disabled:text-muted-foreground',
                    selected && 'border-ring bg-accent',
                  )}
                >
                  {item ? `${item.type}: ${evidenceTitle(item)}` : 'Evidence not loaded'}
                </button>
              </li>
            )
          })}
        </ul>
      ) : null}
    </>
  )
}
