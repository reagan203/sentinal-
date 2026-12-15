import { Link } from 'react-router'
import type { IncidentSummary } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { stateLabel, stateTone } from '@/lib/incident-state'
import { summariseIncidents } from './incident-summary'

const RECENT_LIMIT = 5

export default function IncidentOverview({ incidents }: { incidents: readonly IncidentSummary[] }) {
  const counts = summariseIncidents(incidents)
  const tiles = [
    { label: 'Active incidents', value: counts.active },
    { label: 'Critical active', value: counts.criticalActive },
    { label: 'Awaiting approval', value: counts.awaitingApproval },
    { label: 'Resolved or closed', value: counts.resolved },
  ]
  const recent = [...incidents]
    .sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt))
    .slice(0, RECENT_LIMIT)

  return (
    <div className="space-y-4">
      <dl className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        {tiles.map(({ label, value }) => (
          <Card key={label} className="p-4">
            <dt className="text-sm text-muted-foreground">{label}</dt>
            <dd className="mt-1 text-3xl font-semibold">{value}</dd>
          </Card>
        ))}
      </dl>
      {incidents.length === 0 ? (
        <Card className="p-6 text-sm text-muted-foreground">No incidents recorded yet.</Card>
      ) : (
        <div className="grid gap-4 lg:grid-cols-2">
          <Card>
            <CardHeader>
              <CardTitle id="status-breakdown">Status breakdown</CardTitle>
            </CardHeader>
            <CardContent>
              <ul aria-labelledby="status-breakdown" className="space-y-3">
                {counts.byState.map(({ state, count }) => (
                  <li key={state} className="flex items-center gap-3">
                    <div className="w-48 shrink-0">
                      <Badge variant={stateTone(state)}>{stateLabel(state)}</Badge>
                    </div>
                    <div className="h-1.5 min-w-0 flex-1 rounded-full bg-muted" aria-hidden="true">
                      <div
                        className="h-full rounded-full bg-muted-foreground"
                        style={{ width: `${(count / incidents.length) * 100}%` }}
                      />
                    </div>
                    <span className="text-sm tabular-nums">{count}</span>
                  </li>
                ))}
              </ul>
            </CardContent>
          </Card>
          <Card>
            <CardHeader>
              <CardTitle id="recent-incidents">Recent incidents</CardTitle>
            </CardHeader>
            <CardContent>
              <ul aria-labelledby="recent-incidents" className="divide-y">
                {recent.map((incident) => (
                  <li
                    key={incident.id}
                    className="flex flex-wrap items-center justify-between gap-2 py-3 first:pt-0 last:pb-0"
                  >
                    <div className="min-w-0">
                      <Link
                        to={`/incidents/${incident.key}`}
                        className="text-sm font-medium underline-offset-4 hover:underline"
                      >
                        {incident.key}: {incident.title}
                      </Link>
                      <p className="mt-0.5 text-xs text-muted-foreground">
                        {incident.severity} severity, started {formatDateTime(incident.startedAt)}
                      </p>
                    </div>
                    <Badge variant={stateTone(incident.state)}>{stateLabel(incident.state)}</Badge>
                  </li>
                ))}
              </ul>
            </CardContent>
          </Card>
        </div>
      )}
    </div>
  )
}
