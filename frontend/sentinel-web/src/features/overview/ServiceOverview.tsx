import type { HealthStatus } from '@/api/generated/model'
import {
  useGetServiceHealth,
  useGetServiceMetrics,
  useListDetectionRules,
} from '@/api/generated/services/services'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import QueryPanel from '@/components/QueryPanel'
import { formatDateTime, formatPercent } from '@/lib/format'
import { CHART_POINTS, errorRateThreshold, latestPoints } from './error-rate-chart-data'
import ErrorRateChart from './ErrorRateChart'

/** The hub's overview group carries no telemetry, so health and metrics are polled. */
const polling = { query: { refetchInterval: 15_000 } }

const healthTones = {
  Healthy: 'healthy',
  Degraded: 'degraded',
  Critical: 'critical',
} as const satisfies Record<HealthStatus, string>

const simulatedBadge = <Badge variant="secondary">Simulated data</Badge>

export default function ServiceOverview({ serviceId, serviceName }: { serviceId: string; serviceName: string }) {
  const health = useGetServiceHealth(serviceId, { environment: 'production' }, polling)
  const metrics = useGetServiceMetrics(serviceId, { name: 'error_rate' }, polling)
  const rules = useListDetectionRules(serviceId)
  const threshold = rules.data ? errorRateThreshold(rules.data) : null

  return (
    <div className="grid gap-4 lg:grid-cols-3">
      <Card>
        <CardHeader>
          <CardTitle>{serviceName}</CardTitle>
          <CardDescription>Production health</CardDescription>
        </CardHeader>
        <CardContent>
          <QueryPanel name="service health" query={health}>
            {(data) => (
              <>
                <div className="flex flex-wrap gap-2">
                  <Badge variant={healthTones[data.status]}>{data.status}</Badge>
                  {data.simulated ? simulatedBadge : null}
                </div>
                <dl className="mt-4 space-y-2 text-sm">
                  {[
                    ['Error rate', formatPercent(data.errorRate)],
                    ['p95 latency', `${Math.round(data.p95Ms)} ms`],
                    ['Pool usage', `${data.poolPct.toFixed(1)}%`],
                    ['Request rate', `${data.requestRate.toFixed(1)}/s`],
                  ].map(([label, value]) => (
                    <div key={label} className="flex justify-between gap-4">
                      <dt className="text-muted-foreground">{label}</dt>
                      <dd className="tabular-nums">{value}</dd>
                    </div>
                  ))}
                </dl>
                <p className="mt-4 text-xs text-muted-foreground">
                  {data.simulated
                    ? `Fixed snapshot from ${formatDateTime(data.observedAt)}. It does not follow the incident replay.`
                    : `Observed ${formatDateTime(data.observedAt)}`}
                </p>
              </>
            )}
          </QueryPanel>
        </CardContent>
      </Card>
      <Card className="min-w-0 lg:col-span-2">
        <CardHeader>
          <CardTitle>Error rate</CardTitle>
          <CardDescription>{serviceName}, production</CardDescription>
        </CardHeader>
        <CardContent>
          <QueryPanel name="error rate" query={metrics}>
            {(data) => {
              const points = latestPoints(data.points)
              if (points.length === 0) {
                return <p className="text-sm text-muted-foreground">No error-rate data for this period.</p>
              }
              return (
                <>
                  <div className="mb-4 flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
                    {data.simulated ? simulatedBadge : null}
                    <span>
                      {points.length < CHART_POINTS
                        ? `Only ${points.length} of ${CHART_POINTS} points available`
                        : `Latest ${CHART_POINTS} points`}
                    </span>
                  </div>
                  <ErrorRateChart points={points} threshold={threshold} />
                </>
              )
            }}
          </QueryPanel>
          {rules.isError && !rules.data ? (
            <p role="alert" className="mt-3 text-sm">
              Could not load the alert threshold.
            </p>
          ) : null}
          {rules.data && threshold === null ? (
            <p className="mt-3 text-sm text-muted-foreground">
              No error-rate alert rule is enabled for this service.
            </p>
          ) : null}
        </CardContent>
      </Card>
    </div>
  )
}
