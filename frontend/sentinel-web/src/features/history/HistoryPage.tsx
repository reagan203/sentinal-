import { keepPreviousData } from '@tanstack/react-query'
import { lazy, Suspense, useId, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useListIncidents } from '@/api/generated/incidents/incidents'
import { IncidentState, Severity, type IncidentSummary } from '@/api/generated/model'
import { useListEnvironments } from '@/api/generated/system/system'
import { SimulatedTag } from '@/components/LiveStatus'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { stateLabel, stateTone, statusGroups } from '@/lib/incident-state'
import { screens } from '@/lib/precinct'
import { servicesOf } from '@/lib/services'
import { usingMockData } from '@/realtime/app-incident-stream'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import {
  isFiltered,
  PAGE_SIZES,
  readHistoryQuery,
  SEARCH_MAX,
  toListParams,
  writeHistoryQuery,
  type HistoryQuery,
} from './history-query'
// The Markdown renderer is only needed once a report is opened, so it loads on demand.
const ReportPanel = lazy(() => import('./ReportPanel'))

const selectClass =
  'h-9 w-full rounded-md border bg-background px-2 text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring sm:w-auto'

const severityVariant: Record<Severity, 'critical' | 'degraded' | 'outline' | 'secondary'> = {
  Critical: 'critical',
  High: 'degraded',
  Medium: 'outline',
  Low: 'secondary',
}

/**
 * History (UI-10): every incident, searched and filtered on the server, paged, with the incident
 * report. The whole view lives in the URL query, so it can be bookmarked and shared.
 */
export default function HistoryPage() {
  const [params, setParams] = useSearchParams()
  const query = readHistoryQuery(params)
  const incidents = useListIncidents(toListParams(query), { query: { placeholderData: keepPreviousData } })
  const environments = useListEnvironments()
  const services = servicesOf(environments.data ?? [])
  const ids = { q: useId(), status: useId(), service: useId(), severity: useId(), pageSize: useId() }
  const status = statusValue(query.status)

  // Any filter change starts again at page 1; the open report stays open.
  const update = (next: Partial<HistoryQuery>) => setParams(writeHistoryQuery({ ...query, page: 1, ...next }))
  const search = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    update({ q: String(new FormData(event.currentTarget).get('q') ?? '').trim() || undefined })
  }
  const reset = () => setParams(writeHistoryQuery({ report: query.report }))
  const reportCloseTo = `/history${withQuery(writeHistoryQuery({ ...query, report: undefined }))}`

  return (
    <section>
      <PageHeader title={screens.history.title}>{usingMockData() ? <SimulatedTag /> : null}</PageHeader>

      <div className="space-y-4">
        <Card className="p-4">
          <form
            role="search"
            aria-label="Filter incidents"
            className="flex flex-col gap-3 sm:flex-row sm:flex-wrap sm:items-end"
            onSubmit={search}
          >
            <div className="flex flex-col gap-1">
              <label htmlFor={ids.q} className="text-xs text-muted-foreground">
                Search
              </label>
              <div className="flex gap-2">
                {/* The URL owns the value; a new key makes Back, Reset and shared links show in the box. */}
                <input
                  key={query.q ?? ''}
                  id={ids.q}
                  name="q"
                  type="search"
                  maxLength={SEARCH_MAX}
                  defaultValue={query.q ?? ''}
                  placeholder="Key, title or service"
                  className={`${selectClass} min-w-0 flex-1 sm:w-56`}
                />
                <Button type="submit" variant="outline">
                  Search
                </Button>
              </div>
            </div>
            <div className="flex flex-col gap-1">
              <label htmlFor={ids.status} className="text-xs text-muted-foreground">
                Status
              </label>
              <select
                id={ids.status}
                value={status}
                onChange={(e) => update({ status: statusFrom(e.target.value) })}
                className={selectClass}
              >
                <option value="">All statuses</option>
                {/* A link can ask for any set of statuses; name it, so the filter never looks off. */}
                {status === OTHER_SET ? <option value={OTHER_SET}>{query.status.map(stateLabel).join(', ')}</option> : null}
                <optgroup label="Groups">
                  {Object.entries(statusGroups).map(([key, group]) => (
                    <option key={key} value={GROUP + key}>
                      {group.label}
                    </option>
                  ))}
                </optgroup>
                <optgroup label="One status">
                  {IncidentState.options.map((state) => (
                    <option key={state} value={state}>
                      {stateLabel(state)}
                    </option>
                  ))}
                </optgroup>
              </select>
            </div>
            {services.length > 1 || query.service ? (
              <div className="flex flex-col gap-1">
                <label htmlFor={ids.service} className="text-xs text-muted-foreground">
                  Service
                </label>
                <select
                  id={ids.service}
                  value={query.service ?? ''}
                  onChange={(e) => update({ service: e.target.value || undefined })}
                  className={selectClass}
                >
                  <option value="">All services</option>
                  {query.service && !services.some((service) => service.id === query.service) ? (
                    <option value={query.service}>Unknown service</option>
                  ) : null}
                  {services.map((service) => (
                    <option key={service.id} value={service.id}>
                      {service.name}
                    </option>
                  ))}
                </select>
              </div>
            ) : null}
            <div className="flex flex-col gap-1">
              <label htmlFor={ids.severity} className="text-xs text-muted-foreground">
                Severity
              </label>
              <select
                id={ids.severity}
                value={query.severity ?? ''}
                onChange={(e) => update({ severity: (e.target.value || undefined) as Severity | undefined })}
                className={selectClass}
              >
                <option value="">All severities</option>
                {Severity.options.map((severity) => (
                  <option key={severity} value={severity}>
                    {severity}
                  </option>
                ))}
              </select>
            </div>
            <div className="flex flex-col gap-1">
              <label htmlFor={ids.pageSize} className="text-xs text-muted-foreground">
                Per page
              </label>
              <select
                id={ids.pageSize}
                value={query.pageSize}
                onChange={(e) => update({ pageSize: Number(e.target.value) })}
                className={selectClass}
              >
                {[...new Set([...PAGE_SIZES, query.pageSize])].sort((a, b) => a - b).map((size) => (
                  <option key={size} value={size}>
                    {size}
                  </option>
                ))}
              </select>
            </div>
            <Button type="button" variant="outline" onClick={reset} disabled={!isFiltered(query) && query.page === 1}>
              Reset filters
            </Button>
          </form>
          {query.ignored.length > 0 ? (
            <p role="status" className="mt-3 text-sm text-muted-foreground">
              Ignored values that are not valid: {query.ignored.join(', ')}.
            </p>
          ) : null}
        </Card>

        {query.report ? (
          <Suspense
            fallback={
              <div role="status">
                <span className="sr-only">Loading the report viewer…</span>
                <div className="h-40 animate-pulse rounded-md bg-muted/70 motion-reduce:animate-none" aria-hidden="true" />
              </div>
            }
          >
            <ReportPanel key={query.report} incidentRef={query.report} closeTo={reportCloseTo} />
          </Suspense>
        ) : null}

        <Card className="p-4">
          <QueryPanel name="incidents" query={incidents}>
            {(data) => (
              <IncidentResults
                items={data.items}
                total={data.total}
                query={query}
                onReset={reset}
                onPage={(page) => setParams(writeHistoryQuery({ ...query, page }))}
              />
            )}
          </QueryPanel>
        </Card>
      </div>
    </section>
  )
}

const GROUP = 'group:'
const OTHER_SET = 'set'

/** The status select's value for a set of states: one state, a named group, or any other set. */
function statusValue(status: readonly IncidentState[]): string {
  if (status.length === 0) return ''
  if (status.length === 1) return status[0]
  const group = Object.entries(statusGroups).find(
    ([, { states }]) => states.length === status.length && states.every((state) => status.includes(state)),
  )
  return group ? GROUP + group[0] : OTHER_SET
}

function statusFrom(value: string): readonly IncidentState[] {
  if (value === '') return []
  if (value.startsWith(GROUP)) return statusGroups[value.slice(GROUP.length) as keyof typeof statusGroups].states
  return [value as IncidentState]
}

const withQuery = (params: URLSearchParams) => {
  const s = params.toString()
  return s ? `?${s}` : ''
}

function IncidentResults({
  items,
  total,
  query,
  onReset,
  onPage,
}: {
  items: IncidentSummary[]
  total: number
  query: HistoryQuery
  onReset: () => void
  onPage: (page: number) => void
}) {
  const captionId = useId()
  const pages = Math.max(1, Math.ceil(total / query.pageSize))

  if (total === 0) {
    return isFiltered(query) ? (
      <div className="space-y-2 text-sm">
        <h2 className="text-base font-semibold">No matches</h2>
        <p className="text-muted-foreground">No incident matches these filters.</p>
        <Button size="sm" variant="outline" onClick={onReset}>
          Reset filters
        </Button>
      </div>
    ) : (
      <div className="space-y-1 text-sm">
        <h2 className="text-base font-semibold">No incidents yet</h2>
        <p className="text-muted-foreground">Sentinel has not opened any incident. They will be listed here.</p>
      </div>
    )
  }

  if (items.length === 0) {
    return (
      <div className="space-y-2 text-sm">
        <h2 className="text-base font-semibold">No incidents on this page</h2>
        <p className="text-muted-foreground">
          Page {query.page} is past the end; there are {pages} page{pages === 1 ? '' : 's'}.
        </p>
        <Button size="sm" variant="outline" onClick={() => onPage(1)}>
          Go to page 1
        </Button>
      </div>
    )
  }

  const first = (query.page - 1) * query.pageSize + 1
  const last = first + items.length - 1
  const reportHref = (key: string) => `/history${withQuery(writeHistoryQuery({ ...query, report: key }))}`

  return (
    <div className="space-y-3">
      <h2 id={captionId} className="text-sm text-muted-foreground">
        Incidents {first}–{last} of {total}
      </h2>
      <div tabIndex={0} role="group" aria-labelledby={captionId} className="relative overflow-x-auto rounded-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
        <table className="w-full min-w-[44rem] text-left text-sm">
          <caption className="sr-only">Incidents, page {query.page} of {pages}</caption>
          <thead>
            <tr className="text-xs text-muted-foreground">
              {['Incident', 'Service', 'Severity', 'Status', 'Started', 'Resolved', 'Report'].map((h) => (
                <th key={h} scope="col" className="py-1.5 pr-3 font-medium">
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {items.map((incident) => (
              <tr key={incident.id} className="border-t align-top">
                <th scope="row" className="py-2 pr-3 font-normal">
                  <Link to={`/incidents/${incident.key}`} className="font-medium underline-offset-4 hover:underline">
                    {incident.key}
                  </Link>
                  <span className="block text-xs text-muted-foreground [overflow-wrap:anywhere]">{incident.title}</span>
                </th>
                <td className="py-2 pr-3">{incident.serviceName}</td>
                <td className="py-2 pr-3">
                  <Badge variant={severityVariant[incident.severity]}>{incident.severity}</Badge>
                </td>
                <td className="py-2 pr-3">
                  <Badge variant={stateTone(incident.state)}>{stateLabel(incident.state)}</Badge>
                </td>
                <td className="py-2 pr-3 whitespace-nowrap">{formatDateTime(incident.startedAt)}</td>
                <td className="py-2 pr-3 whitespace-nowrap">
                  {incident.resolvedAt ? formatDateTime(incident.resolvedAt) : 'Not resolved'}
                </td>
                <td className="py-2">
                  <Link
                    to={reportHref(incident.key)}
                    aria-current={query.report === incident.key ? 'true' : undefined}
                    className="text-shift-accent underline-offset-4 hover:underline"
                  >
                    View report{' '}<span className="sr-only">for {incident.key}</span>
                  </Link>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <nav aria-label="Pages" className="flex flex-wrap items-center justify-between gap-2 text-sm">
        <span>
          Page {query.page} of {pages}
        </span>
        <div className="flex gap-2">
          <Button size="sm" variant="outline" disabled={query.page <= 1} onClick={() => onPage(query.page - 1)}>
            Previous page
          </Button>
          <Button size="sm" variant="outline" disabled={query.page >= pages} onClick={() => onPage(query.page + 1)}>
            Next page
          </Button>
        </div>
      </nav>
    </div>
  )
}
