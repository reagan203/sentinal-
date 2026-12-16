import { ChevronRight, Clock } from 'lucide-react'
import { Link } from 'react-router'
import {
  getServiceHealthParamsEnvironmentDefault as ENVIRONMENT,
  type DetectionRule,
  type HealthStatus,
  type ServiceHealth,
} from '@/api/generated/model'
import {
  useGetServiceHealth,
  useGetServiceMetrics,
  useListDetectionRules,
} from '@/api/generated/services/services'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import QueryPanel from '@/components/QueryPanel'
import { formatDateTime, formatPercent } from '@/lib/format'
import { REFRESH_MS } from '@/lib/refresh'
import { cn } from '@/lib/utils'
import { CHART_POINTS, latestPoints, ruleThreshold } from './error-rate-chart-data'
import ErrorRateChart from './ErrorRateChart'

/** The hub's overview group carries no telemetry, so health and metrics are polled. */
const polling = { query: { refetchInterval: REFRESH_MS.idle } }

const healthTones = {
  Unknown: 'none',
  Healthy: 'healthy',
  Degraded: 'degraded',
  Critical: 'critical',
} as const satisfies Record<HealthStatus, string>

const dotColour = {
  none: 'bg-muted-foreground',
  healthy: 'bg-status-healthy',
  degraded: 'bg-status-degraded',
  critical: 'bg-status-critical',
} as const

const simulatedBadge = <Badge variant="secondary">Simulated data</Badge>

/** An empty meter keeps a sliver, so it still reads as a meter. */
const MIN_METER = 0.02
/** From this share of the alert threshold on, a meter turns amber. */
const WARN_FROM = 0.5

/**
 * Where a reading sits on its meter, 0..1, and the colour that says how worried to be. A meter is
 * full at the alert threshold, so a full meter means the rule is firing.
 */
function level(fraction: number): { width: number; colour: string } {
  const width = Math.max(MIN_METER, Math.min(1, fraction))
  const colour = fraction > 1 ? 'bg-status-critical' : width >= WARN_FROM ? 'bg-status-degraded' : 'bg-status-healthy'
  return { width, colour }
}

interface Meter {
  label: string
  value: string
  /** Reading / alert threshold; null when no enabled rule gives the reading a ceiling. */
  fraction: number | null
}

function meters(health: ServiceHealth, rules: readonly DetectionRule[]): Meter[] {
  // Its readings are all 0 then, and a zero would look like good news.
  if (health.status === 'Unknown') return ['Errors', 'p95', 'Pool', 'Traffic'].map((label) => ({ label, value: '–', fraction: null }))
  const of = (reading: number, kind: DetectionRule['kind']) => {
    const threshold = ruleThreshold(rules, kind)
    return threshold ? reading / threshold : null
  }
  // The pool reading is a percentage and its rule a ratio. Without a rule the pool still ends at 100%.
  const pool = health.poolPct / 100
  return [
    { label: 'Errors', value: formatPercent(health.errorRate), fraction: of(health.errorRate, 'ErrorRate') },
    { label: 'p95', value: `${Math.round(health.p95Ms)} ms`, fraction: of(health.p95Ms, 'LatencyP95') },
    { label: 'Pool', value: `${health.poolPct.toFixed(1)}%`, fraction: of(pool, 'PoolUsage') ?? pool },
    { label: 'Traffic', value: `${health.requestRate.toFixed(1)}/s`, fraction: null },
  ]
}

/**
 * One service as a single statistic bar: health, four meters, and the time of the reading.
 * The name opens Deployments for this service (?service=<serviceId>, UI-09).
 */
function PatrolBar({
  serviceId,
  serviceName,
  health,
  rules,
}: {
  serviceId: string
  serviceName: string
  health: ServiceHealth
  rules: readonly DetectionRule[]
}) {
  const tone = healthTones[health.status]
  return (
    <Card tone={tone} className="group relative">
      <div className="flex flex-col gap-4 p-4 lg:flex-row lg:items-center">
        <div className="flex min-w-0 items-center gap-3 lg:w-72 lg:shrink-0">
          <span
            aria-hidden="true"
            className={cn('size-2.5 shrink-0 rounded-full', dotColour[tone], (tone === 'degraded' || tone === 'critical') && 'animate-pulse motion-reduce:animate-none')}
          />
          <div className="min-w-0 flex-1">
            <h3 className="truncate">
              <Link
                to={`/deployments?service=${encodeURIComponent(serviceId)}`}
                className="block truncate font-semibold after:absolute after:inset-0 after:rounded-lg focus-visible:outline-none focus-visible:after:ring-2 focus-visible:after:ring-ring"
              >
                {serviceName}
              </Link>
            </h3>
            <p className="text-xs text-muted-foreground">{health.environment}</p>
          </div>
          <div className="flex shrink-0 flex-col items-end gap-1">
            <Badge variant={tone === 'none' ? 'outline' : tone}>{health.status === 'Unknown' ? 'No data' : health.status}</Badge>
            {health.simulated ? simulatedBadge : null}
          </div>
        </div>
        <dl className="grid flex-1 grid-cols-2 gap-x-6 gap-y-3 sm:grid-cols-4">
          {meters(health, rules).map(({ label, value, fraction }) => {
            const meter = fraction === null ? null : level(fraction)
            return (
              // A <dl> group may hold only <dt> and <dd>, so the meter is a hidden <dd> that wraps
              // onto its own row.
              <div key={label} className="flex min-w-0 flex-wrap items-baseline justify-between gap-x-2">
                <dt className="text-xs text-muted-foreground">{label}</dt>
                <dd className="text-sm font-semibold tabular-nums">{value}</dd>
                <dd className="mt-1.5 h-1.5 basis-full rounded-full bg-muted" aria-hidden="true">
                  {meter ? (
                    <div className={cn('h-full rounded-full', meter.colour)} style={{ width: `${meter.width * 100}%` }} />
                  ) : health.status === 'Unknown' ? null : (
                    <div className="h-full w-full rounded-full bg-chart/40" />
                  )}
                </dd>
              </div>
            )
          })}
        </dl>
        <div className="flex items-center justify-between gap-2 lg:w-44 lg:shrink-0 lg:justify-end">
          <p
            className="flex items-center gap-1 text-xs text-muted-foreground"
            title={health.simulated ? 'A fixed snapshot: it does not follow the incident replay.' : undefined}
          >
            <Clock className="size-3" aria-hidden="true" />
            {health.simulated ? `Snapshot ${formatDateTime(health.observedAt)}` : `Observed ${formatDateTime(health.observedAt)}`}
          </p>
          <ChevronRight
            className="size-4 shrink-0 text-muted-foreground transition-transform group-hover:translate-x-0.5"
            aria-hidden="true"
          />
        </div>
      </div>
    </Card>
  )
}

export default function ServiceOverview({ serviceId, serviceName }: { serviceId: string; serviceName: string }) {
  const health = useGetServiceHealth(serviceId, { environment: ENVIRONMENT }, polling)
  const metrics = useGetServiceMetrics(serviceId, { name: 'error_rate' }, polling)
  const rules = useListDetectionRules(serviceId)
  const threshold = rules.data ? ruleThreshold(rules.data, 'ErrorRate') : null

  return (
    <div className="space-y-4">
      <QueryPanel name="service health" query={health}>
        {(data) => <PatrolBar serviceId={serviceId} serviceName={serviceName} health={data} rules={rules.data ?? []} />}
      </QueryPanel>
      <Card className="min-w-0">
        <CardHeader className="flex-row items-start justify-between gap-4 pb-2">
          <div className="space-y-1">
            <CardTitle as="h3">Error rate</CardTitle>
            <p className="text-xs text-muted-foreground">{serviceName} · {ENVIRONMENT}</p>
          </div>
          <div className="flex flex-wrap justify-end gap-x-4 gap-y-1">
            {(
              [
                ['/alert-rules', 'Alert rules'],
                ['/deployments', 'Deployments'],
              ] as const
            ).map(([path, label]) => (
              <Link
                key={path}
                to={`${path}?service=${encodeURIComponent(serviceId)}`}
                // At least 24px tall, so neighbouring links are easy to tap (WCAG 2.5.8).
                className="flex min-h-6 items-center gap-1 text-xs font-medium text-shift-accent hover:underline"
              >
                {label}
                <ChevronRight className="size-3.5" aria-hidden="true" />
              </Link>
            ))}
          </div>
        </CardHeader>
        <CardContent>
          <QueryPanel name="error rate" query={metrics}>
            {(data) => {
              const points = latestPoints(data.points)
              if (points.length === 0) {
                return <p className="text-sm text-muted-foreground">No error-rate data for this period.</p>
              }
              return (
                <ErrorRateChart
                  points={points}
                  threshold={threshold}
                  meta={
                    <>
                      {data.simulated ? simulatedBadge : null}
                      <span>
                        {points.length < CHART_POINTS
                          ? `Only ${points.length} of ${CHART_POINTS} points available`
                          : `Latest ${CHART_POINTS} points`}
                      </span>
                    </>
                  }
                />
              )
            }}
          </QueryPanel>
          {rules.isError && !rules.data ? (
            <p role="alert" className="mt-3 text-sm">
              Could not load the alert threshold.
            </p>
          ) : null}
          {rules.data && threshold === null ? (
            <p className="mt-3 text-sm text-muted-foreground">No error-rate alert rule is enabled for this service.</p>
          ) : null}
        </CardContent>
      </Card>
    </div>
  )
}
