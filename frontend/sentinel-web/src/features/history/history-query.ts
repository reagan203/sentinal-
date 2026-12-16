import {
  IncidentState,
  listIncidentsParamsPageSizeDefault as DEFAULT_PAGE_SIZE,
  listIncidentsParamsPageSizeMax as MAX_PAGE_SIZE,
  listIncidentsParamsQMax,
  Severity,
  type ListIncidentsParams,
} from '@/api/generated/model'

/**
 * History's URL query (UI-10, UI-T31). Only what GET /incidents supports is read: `status` (an
 * IncidentState, repeated to match any of several), `service` (a service id), `severity` (one Severity), `q` (text in the key, title or service), `page` and
 * `pageSize` (1-100). `report` names the incident whose report is open.
 */
export const PAGE_SIZES = [DEFAULT_PAGE_SIZE, 50, MAX_PAGE_SIZE] as const
export const SEARCH_MAX = listIncidentsParamsQMax

export interface HistoryQuery {
  /** Empty means every status. */
  status: readonly IncidentState[]
  service: string | undefined
  severity: Severity | undefined
  q: string | undefined
  page: number
  pageSize: number
  report: string | undefined
  /** Query values that were present but not valid, so the screen can say they were ignored. */
  ignored: string[]
}

const UUID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i

function positiveInt(value: string | null): number | undefined {
  if (value === null || !/^\d+$/.test(value)) return undefined
  const n = Number(value)
  return n >= 1 ? n : undefined
}

export function readHistoryQuery(params: URLSearchParams): HistoryQuery {
  const ignored: string[] = []
  const pick = <T,>(name: string, parse: (raw: string) => T | undefined): T | undefined => {
    const raw = params.get(name)
    if (raw === null || raw === '') return undefined
    const value = parse(raw)
    if (value === undefined) ignored.push(`${name}=${raw}`)
    return value
  }

  const status: IncidentState[] = []
  for (const raw of new Set(params.getAll('status'))) {
    const parsed = IncidentState.safeParse(raw)
    if (parsed.success) status.push(parsed.data)
    else if (raw !== '') ignored.push(`status=${raw}`)
  }
  const service = pick('service', (raw) => (UUID.test(raw) ? raw : undefined))
  const severity = pick('severity', (raw) => {
    const parsed = Severity.safeParse(raw)
    return parsed.success ? parsed.data : undefined
  })
  const q = pick('q', (raw) => (raw.trim().length <= SEARCH_MAX ? raw.trim() : undefined)) || undefined
  const page = pick('page', (raw) => positiveInt(raw)) ?? 1
  const pageSize = pick('pageSize', (raw) => {
    const n = positiveInt(raw)
    return n !== undefined && n <= MAX_PAGE_SIZE ? n : undefined
  }) ?? DEFAULT_PAGE_SIZE
  const report = params.get('report') || undefined

  return { status, service, severity, q, page, pageSize, report, ignored }
}

/** The URL query for a view; defaults are left out so links stay short. */
export function writeHistoryQuery(query: Partial<Omit<HistoryQuery, 'ignored'>>): URLSearchParams {
  const params = new URLSearchParams()
  for (const state of query.status ?? []) params.append('status', state)
  if (query.service) params.set('service', query.service)
  if (query.severity) params.set('severity', query.severity)
  if (query.q) params.set('q', query.q)
  if (query.page && query.page > 1) params.set('page', String(query.page))
  if (query.pageSize && query.pageSize !== DEFAULT_PAGE_SIZE) params.set('pageSize', String(query.pageSize))
  if (query.report) params.set('report', query.report)
  return params
}

/** A link to History with these filters, e.g. from Overview. */
export function historyHref(query: Partial<Omit<HistoryQuery, 'ignored'>> = {}): string {
  const search = writeHistoryQuery(query).toString()
  return search ? `/history?${search}` : '/history'
}

export function toListParams(query: HistoryQuery): ListIncidentsParams {
  return {
    ...(query.status.length > 0 ? { status: [...query.status] } : {}),
    ...(query.service ? { serviceId: query.service } : {}),
    ...(query.severity ? { severity: query.severity } : {}),
    ...(query.q ? { q: query.q } : {}),
    page: query.page,
    pageSize: query.pageSize,
  }
}

export const isFiltered = (query: HistoryQuery) =>
  query.status.length > 0 || query.service !== undefined || query.severity !== undefined || query.q !== undefined
