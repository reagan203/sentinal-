import { useId } from 'react'
import type { ValidationOutcome, ValidationRun } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { formatDateTime } from '@/lib/format'
import { latestRun } from './decision'

const outcomeTone: Record<ValidationOutcome, 'healthy' | 'critical' | 'degraded'> = {
  Passed: 'healthy',
  Failed: 'critical',
  Inconclusive: 'degraded',
}

function seconds(ms: number): string {
  return ms >= 10_000 ? `${Math.round(ms / 1000)} s` : `${(ms / 1000).toFixed(1)} s`
}

/**
 * Sandbox results for the latest validation run: outcome, passed and failed counts, the names of the
 * failing tests (UI-T23) and the log.
 */
export default function ValidationPanel({ runs }: { runs: readonly ValidationRun[] }) {
  const failedId = useId()
  const run = latestRun(runs)
  if (!run) {
    return <p className="text-sm text-muted-foreground">This fix has not been run in the sandbox yet.</p>
  }
  const failedTests = [...new Set(run.report.failedTests ?? [])]
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-3">
        <span className="text-sm text-muted-foreground">Outcome</span>
        <Badge variant={outcomeTone[run.outcome]}>{run.outcome}</Badge>
        {runs.length > 1 ? (
          <span className="text-xs text-muted-foreground">Latest of {runs.length} runs</span>
        ) : null}
      </div>
      <dl aria-label="Test results" className="grid grid-cols-2 gap-4 sm:grid-cols-4">
        <div>
          <dt className="text-xs text-muted-foreground">Passed</dt>
          <dd className="text-2xl font-semibold tabular-nums text-status-healthy">{run.passed}</dd>
        </div>
        <div>
          <dt className="text-xs text-muted-foreground">Failed</dt>
          <dd className={`text-2xl font-semibold tabular-nums ${run.failed > 0 ? 'text-status-critical' : ''}`}>{run.failed}</dd>
        </div>
        <div>
          <dt className="text-xs text-muted-foreground">Duration</dt>
          <dd className="mt-1.5 text-sm tabular-nums">{seconds(run.durationMs)}</dd>
        </div>
        <div>
          <dt className="text-xs text-muted-foreground">Run at</dt>
          <dd className="mt-1.5 text-sm">{formatDateTime(run.executedAt)}</dd>
        </div>
      </dl>
      {failedTests.length > 0 ? (
        <div className="space-y-1">
          <h3 id={failedId} className="text-sm font-medium">
            Failing tests
          </h3>
          <ul aria-labelledby={failedId} className="space-y-1 font-mono text-xs">
            {failedTests.map((test) => (
              <li key={test} className="[overflow-wrap:anywhere]">
                {test}
              </li>
            ))}
          </ul>
        </div>
      ) : null}
      {run.logs ? (
        <details className="rounded-md border">
          <summary className="cursor-pointer px-3 py-2 text-sm font-medium">Sandbox log</summary>
          <pre className="max-h-64 overflow-auto border-t px-3 py-2 font-mono text-xs whitespace-pre-wrap [overflow-wrap:anywhere]">
            {run.logs}
          </pre>
        </details>
      ) : null}
    </div>
  )
}
