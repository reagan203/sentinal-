import type { GoldenSignals, Verification } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { formatDateTime } from '@/lib/format'

/**
 * Before/after golden signals and the verdict for one deployment (UI-T29). Every value and the
 * verdict come from GET /deployments/{id}/verification; nothing is computed into a verdict here.
 * The table is the accessible form; the paired bars only repeat it for the eye.
 */

const verdictVariant: Record<Verification['result'], 'healthy' | 'critical' | 'degraded' | 'secondary'> = {
  Passed: 'healthy',
  Failed: 'critical',
  Inconclusive: 'degraded',
  Pending: 'secondary',
}

interface Row {
  label: string
  unit: string
  read: (signals: GoldenSignals) => number | undefined
  format: (value: number) => string
}

const rows: Row[] = [
  { label: 'Error rate', unit: '%', read: (s) => s.errorRate, format: (v) => (v * 100).toFixed(1) },
  { label: 'p95 latency', unit: 'ms', read: (s) => s.p95Ms, format: (v) => String(Math.round(v)) },
  { label: 'Connection pool in use', unit: '%', read: (s) => s.poolPct, format: (v) => v.toFixed(1) },
  { label: 'Requests', unit: 'count', read: (s) => s.requests, format: (v) => v.toLocaleString('en-US') },
]

export function VerdictBadge({ result }: { result: Verification['result'] }) {
  return (
    <Badge variant={verdictVariant[result]}>
      <span className="sr-only">Verdict: </span>
      {result}
    </Badge>
  )
}

export default function VerificationPanel({ verification, version }: { verification: Verification; version: string }) {
  const visible = rows.filter((row) => row.read(verification.baseline) !== undefined || row.read(verification.post) !== undefined)
  return (
    <div className="space-y-3 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-muted-foreground">Verdict</span>
        <VerdictBadge result={verification.result} />
        <span className="text-xs text-muted-foreground">Checked {formatDateTime(verification.checkedAt)}</span>
      </div>
      {verification.reason ? <p className="[overflow-wrap:anywhere]">{verification.reason}</p> : null}
      <table className="w-full text-left">
        <caption className="sr-only">Before and after deploying version {version}</caption>
        <thead>
          <tr className="text-xs text-muted-foreground">
            <th scope="col" className="py-1 pr-2 font-medium">
              Metric
            </th>
            <th scope="col" className="py-1 pr-2 text-right font-medium">
              Before
            </th>
            <th scope="col" className="py-1 text-right font-medium">
              After
            </th>
          </tr>
        </thead>
        <tbody>
          {visible.map((row) => {
            const before = row.read(verification.baseline)
            const after = row.read(verification.post)
            return (
              <tr key={row.label} className="border-t align-top">
                <th scope="row" className="py-2 pr-2 font-normal">
                  {row.label} ({row.unit})
                  <Bars before={before} after={after} />
                </th>
                <td className="py-2 pr-2 text-right tabular-nums">{before === undefined ? 'Not reported' : row.format(before)}</td>
                <td className="py-2 text-right font-semibold tabular-nums">
                  {after === undefined ? 'Not reported' : row.format(after)}
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
      <p className="flex flex-wrap gap-4 text-xs text-muted-foreground" aria-hidden="true">
        <span className="flex items-center gap-1.5">
          <span className="h-1.5 w-4 rounded-full bg-muted-foreground/50" />
          Before
        </span>
        <span className="flex items-center gap-1.5">
          <span className="h-1.5 w-4 rounded-full bg-chart" />
          After
        </span>
      </p>
    </div>
  )
}

/** Before and after on one scale (the larger of the two), so the change reads at a glance. */
function Bars({ before, after }: { before: number | undefined; after: number | undefined }) {
  const max = Math.max(before ?? 0, after ?? 0)
  if (max <= 0) return null
  const width = (value: number | undefined) => `${((value ?? 0) / max) * 100}%`
  return (
    <span className="mt-1.5 block space-y-1" aria-hidden="true">
      <span className="block h-1.5 rounded-full bg-muted">
        <span className="block h-full rounded-full bg-muted-foreground/50" style={{ width: width(before) }} />
      </span>
      <span className="block h-1.5 rounded-full bg-muted">
        <span className="block h-full rounded-full bg-chart" style={{ width: width(after) }} />
      </span>
    </span>
  )
}
