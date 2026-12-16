import { AlertTriangle, CheckCircle2, ChevronRight, Gavel, Siren, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router'
import type { IncidentSummary } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle, type CardTone } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { isActive, stateLabel, stateTone } from '@/lib/incident-state'
import { cn } from '@/lib/utils'
import { historyHref } from '../history/history-query'
import { summariseIncidents } from './incident-summary'

const RECENT_LIMIT = 5

/** Fills a card with a link, so a click anywhere on it navigates. Carries no text of its own. */
function StretchedLink({ to, label }: { to: string; label: string }) {
  return (
    <Link
      to={to}
      aria-label={label}
      className="absolute inset-0 rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    />
  )
}

const newest = (incidents: readonly IncidentSummary[]) =>
  [...incidents].sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt))

/** The case to open for a tile: the newest matching incident, or the filtered history. */
function target(incidents: readonly IncidentSummary[], match: (incident: IncidentSummary) => boolean, fallback: string) {
  const first = newest(incidents).find(match)
  return first ? `/incidents/${first.key}` : fallback
}

interface Tile {
  label: string
  value: number
  tone: CardTone
  icon: LucideIcon
  iconClass: string
  to: string
}

/**
 * Headline counts; each tile opens the place to act on it. GET /incidents filters by one state and
 * one severity only, so a tile that counts several states (active, awaiting approval, resolved or
 * closed, critical and active) cannot open a matching filtered list. It opens its newest case, or
 * the full history (OPEN-QUESTIONS 13).
 */
export function CaseStats({ incidents }: { incidents: readonly IncidentSummary[] }) {
  const counts = summariseIncidents(incidents)
  const awaiting = (incident: IncidentSummary) =>
    incident.state === 'AwaitingApproval' || incident.state === 'AwaitingProductionApproval'
  const tiles: Tile[] = [
    {
      label: 'Active incidents',
      value: counts.active,
      tone: counts.active > 0 ? 'degraded' : 'neutral',
      icon: AlertTriangle,
      iconClass: 'text-status-degraded',
      to: '/history',
    },
    {
      label: 'Critical active',
      value: counts.criticalActive,
      tone: counts.criticalActive > 0 ? 'critical' : 'neutral',
      icon: Siren,
      iconClass: 'text-status-critical',
      to: target(incidents, (i) => isActive(i.state) && i.severity === 'Critical', '/history'),
    },
    {
      label: 'Awaiting approval',
      value: counts.awaitingApproval,
      tone: counts.awaitingApproval > 0 ? 'action' : 'neutral',
      icon: Gavel,
      iconClass: 'text-shift-accent',
      to: target(incidents, awaiting, '/history'),
    },
    {
      label: 'Resolved or closed',
      value: counts.resolved,
      tone: 'healthy',
      icon: CheckCircle2,
      iconClass: 'text-status-healthy',
      to: '/history',
    },
  ]

  return (
    <dl className="grid grid-cols-2 gap-4 lg:grid-cols-4">
      {tiles.map(({ label, value, tone, icon: Icon, iconClass, to }) => (
        <Card
          key={label}
          tone={tone === 'critical' ? 'none' : tone}
          // An active critical incident makes its tile the loudest thing on the page.
          className={cn('group relative cursor-pointer p-4', tone === 'critical' && 'siren')}
        >
          <dt className="flex items-center justify-between gap-2 text-sm text-muted-foreground">
            {label}
            <Icon className={cn('size-4 shrink-0', value > 0 ? iconClass : 'text-muted-foreground')} aria-hidden="true" />
          </dt>
          <dd className="mt-1 text-3xl font-semibold tabular-nums">
            {value}
            <StretchedLink to={to} label={`Open ${label.toLowerCase()}`} />
          </dd>
        </Card>
      ))}
    </dl>
  )
}

/** Breakdown by state and the newest cases. Every row opens its destination. */
export function CaseLists({ incidents }: { incidents: readonly IncidentSummary[] }) {
  const counts = summariseIncidents(incidents)
  const recent = newest(incidents).slice(0, RECENT_LIMIT)

  return (
    <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
      <Card>
        <CardHeader className="flex-row items-center justify-between">
          <CardTitle as="h3" id="status-breakdown">Cases by status</CardTitle>
          <Link to="/history" className="text-xs font-medium text-shift-accent hover:underline">
            History
          </Link>
        </CardHeader>
        <CardContent>
          <ul aria-labelledby="status-breakdown" className="space-y-1">
            {counts.byState.map(({ state, count }) => (
              <li key={state} className="relative flex items-center gap-3 rounded-md px-2 py-1.5 hover:bg-accent/60">
                <div className="w-36 shrink-0 sm:w-44">
                  <Badge variant={stateTone(state)}>{stateLabel(state)}</Badge>
                </div>
                <div className="h-1.5 min-w-0 flex-1 rounded-full bg-muted" aria-hidden="true">
                  <div
                    className="h-full rounded-full bg-primary"
                    style={{ width: `${(count / incidents.length) * 100}%` }}
                  />
                </div>
                <span className="text-sm tabular-nums">{count}</span>
                <Link
                  to={historyHref({ status: state })}
                  aria-label={`Open ${stateLabel(state).toLowerCase()} cases`}
                  className="absolute inset-0 rounded-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                />
              </li>
            ))}
          </ul>
        </CardContent>
      </Card>
      <Card>
        <CardHeader className="flex-row items-center justify-between">
          <CardTitle as="h3" id="recent-incidents">Recent cases</CardTitle>
          <Link to="/history" className="text-xs font-medium text-shift-accent hover:underline">
            History
          </Link>
        </CardHeader>
        <CardContent>
          <ul aria-labelledby="recent-incidents" className="divide-y">
            {recent.map((incident) => (
              <li
                key={incident.id}
                className="group relative -mx-2 flex items-center justify-between gap-2 rounded-md px-2 py-2.5 hover:bg-accent/60"
              >
                <div className="min-w-0">
                  <Link
                    to={`/incidents/${incident.key}`}
                    className="block truncate text-sm font-medium after:absolute after:inset-0 after:rounded-md focus-visible:outline-none focus-visible:after:ring-2 focus-visible:after:ring-ring"
                  >
                    {incident.key}: {incident.title}
                  </Link>
                  <p className="mt-0.5 text-xs text-muted-foreground">
                    {incident.severity} · {formatDateTime(incident.startedAt)}
                  </p>
                </div>
                <div className="flex shrink-0 items-center gap-2">
                  <Badge variant={stateTone(incident.state)}>{stateLabel(incident.state)}</Badge>
                  <ChevronRight className="size-4 text-muted-foreground" aria-hidden="true" />
                </div>
              </li>
            ))}
          </ul>
        </CardContent>
      </Card>
    </div>
  )
}
