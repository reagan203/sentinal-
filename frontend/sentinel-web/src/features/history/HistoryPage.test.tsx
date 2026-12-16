import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router'
import type { IncidentState, IncidentSummary, Severity } from '@/api/generated/model'
import { environments, IDS, incidentReportMarkdown, incidentSummary } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import HistoryPage from './HistoryPage'
import { readHistoryQuery, writeHistoryQuery } from './history-query'

const api = (path: string) => `*/api/v1${path}`

function problem(status: number, title: string) {
  return HttpResponse.json({ type: 'about:blank', title, status }, { status, headers: { 'Content-Type': 'application/problem+json' } })
}

function Location() {
  const location = useLocation()
  return <output data-testid="location">{location.pathname + location.search}</output>
}
const currentUrl = () => screen.getByTestId('location').textContent

function renderPage(path = '/history') {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/history" element={<HistoryPage />} />
        </Routes>
        <Location />
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

const states: IncidentState[] = ['Resolved', 'Investigating', 'AwaitingApproval', 'Escalated']
const severities: Severity[] = ['Critical', 'High', 'Medium', 'Low']

/** 45 incidents; the handler filters and pages like the API and records each request's query. */
function serveIncidents(count = 45) {
  const all: IncidentSummary[] = Array.from({ length: count }, (_, i) => ({
    ...incidentSummary,
    id: `00000000-0000-4000-8000-${String(i + 1).padStart(12, '0')}`,
    key: `INC-${2000 + i}`,
    title: `Case ${i + 1}`,
    state: states[i % states.length],
    severity: severities[i % severities.length],
  }))
  const requests: URLSearchParams[] = []
  server.use(
    http.get(api('/incidents'), ({ request }) => {
      const params = new URL(request.url).searchParams
      requests.push(params)
      const statuses = params.getAll('status')
      const severity = params.get('severity')
      const q = params.get('q')
      const page = Number(params.get('page') ?? 1)
      const pageSize = Number(params.get('pageSize') ?? 20)
      const items = all.filter((i) => (statuses.length === 0 || statuses.includes(i.state)) && (!severity || i.severity === severity) && (!q || i.title.includes(q)))
      return HttpResponse.json({ items: items.slice((page - 1) * pageSize, page * pageSize), page, pageSize, total: items.length })
    }),
  )
  return { all, requests, last: () => requests.at(-1)! }
}

const rows = () => within(screen.getByRole('table')).getAllByRole('rowheader').map((cell) => cell.querySelector('a')!.textContent)
const statusSelect = () => screen.getByRole('combobox', { name: 'Status' })
const severitySelect = () => screen.getByRole('combobox', { name: 'Severity' })

beforeEach(() => {
  vi.stubEnv('VITE_ENABLE_MSW', '')
})
afterEach(() => {
  vi.unstubAllEnvs()
  vi.restoreAllMocks()
})

describe('incident list', () => {
  it('shows loading, then incidents with severity and status from the response', async () => {
    renderPage()
    expect(screen.getByText('Loading incidents…')).toBeInTheDocument()
    const table = await screen.findByRole('table', { name: 'Incidents, page 1 of 1' })
    const row = within(table).getAllByRole('row')[1]
    expect(within(row).getByRole('link', { name: incidentSummary.key })).toHaveAttribute('href', `/incidents/${incidentSummary.key}`)
    expect(row).toHaveTextContent(incidentSummary.severity)
    expect(row).toHaveTextContent('Resolved')
    expect(screen.getByRole('heading', { level: 1, name: 'History' })).toBeInTheDocument()
  })

  it('says when there are no incidents at all', async () => {
    server.use(http.get(api('/incidents'), () => HttpResponse.json({ items: [], page: 1, pageSize: 20, total: 0 })))
    renderPage()
    expect(await screen.findByRole('heading', { name: 'No incidents yet' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'No matches' })).not.toBeInTheDocument()
  })

  it('shows an error with a working retry', async () => {
    let calls = 0
    server.use(
      http.get(api('/incidents'), () => {
        calls++
        return calls === 1 ? problem(500, 'Server error') : HttpResponse.json({ items: [incidentSummary], page: 1, pageSize: 20, total: 1 })
      }),
    )
    renderPage()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Could not load incidents.')
    fireEvent.click(within(alert).getByRole('button', { name: 'Retry' }))
    expect(await screen.findByRole('table')).toBeInTheDocument()
  })

  it('labels mock data as Simulated', async () => {
    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    renderPage()
    expect(screen.getByText('Simulated')).toBeInTheDocument()
  })
})

describe('filters and pagination (UI-T31)', () => {
  it('UI-T31: filters by status on the server and keeps it in the URL', async () => {
    const api = serveIncidents()
    renderPage()
    await screen.findByRole('table')
    fireEvent.change(statusSelect(), { target: { value: 'AwaitingApproval' } })
    await waitFor(() => expect(api.last().get('status')).toBe('AwaitingApproval'))
    expect(currentUrl()).toBe('/history?status=AwaitingApproval')
    await waitFor(() => expect(screen.getByText(/^Incidents 1–\d+ of 11$/)).toBeInTheDocument())
  })

  it('UI-T31: filters by severity on the server', async () => {
    const api = serveIncidents()
    renderPage()
    await screen.findByRole('table')
    fireEvent.change(severitySelect(), { target: { value: 'Critical' } })
    await waitFor(() => expect(api.last().get('severity')).toBe('Critical'))
    expect(currentUrl()).toBe('/history?severity=Critical')
  })

  it('UI-T31: combines status and severity', async () => {
    const api = serveIncidents()
    renderPage('/history?status=Resolved')
    await screen.findByRole('table')
    fireEvent.change(severitySelect(), { target: { value: 'Critical' } })
    await waitFor(() => expect(api.last().toString()).toBe('status=Resolved&severity=Critical&page=1&pageSize=20'))
    await waitFor(() => expect(rows()).toEqual(['INC-2000', 'INC-2004', 'INC-2008', 'INC-2012', 'INC-2016', 'INC-2020', 'INC-2024', 'INC-2028', 'INC-2032', 'INC-2036', 'INC-2040', 'INC-2044']))
  })

  it('searches on the server, starts at page 1, keeps the text in the URL, and reset clears the box', async () => {
    const { last } = serveIncidents()
    renderPage('/history?page=2')
    await screen.findByRole('table')
    const box = () => screen.getByRole('searchbox', { name: 'Search' })
    fireEvent.change(box(), { target: { value: '  Case 7 ' } })
    fireEvent.click(screen.getByRole('button', { name: 'Search' }))
    await waitFor(() => expect(rows()).toEqual(['INC-2006']))
    expect(last().get('q')).toBe('Case 7')
    expect(last().get('page')).toBe('1')
    expect(currentUrl()).toBe('/history?q=Case+7')

    fireEvent.click(screen.getByRole('button', { name: 'Reset filters' }))
    await waitFor(() => expect(currentUrl()).toBe('/history'))
    expect(box()).toHaveValue('')
  })

  it('UI-T31: says "No matches" for an empty filtered result, and reset clears the filters', async () => {
    server.use(http.get(api('/incidents'), ({ request }) => {
      const filtered = new URL(request.url).searchParams.has('status')
      return HttpResponse.json(filtered ? { items: [], page: 1, pageSize: 20, total: 0 } : { items: [incidentSummary], page: 1, pageSize: 20, total: 1 })
    }))
    renderPage('/history?status=Escalated&severity=Low&page=1')
    expect(await screen.findByRole('heading', { name: 'No matches' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'No incidents yet' })).not.toBeInTheDocument()
    fireEvent.click(within(screen.getByRole('heading', { name: 'No matches' }).parentElement!).getByRole('button', { name: 'Reset filters' }))
    expect(await screen.findByRole('table')).toBeInTheDocument()
    expect(currentUrl()).toBe('/history')
    expect(statusSelect()).toHaveValue('')
    expect(severitySelect()).toHaveValue('')
  })

  it('UI-T31: pages through results on the server', async () => {
    const api = serveIncidents()
    renderPage()
    expect(await screen.findByText('Incidents 1–20 of 45')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }))
    expect(await screen.findByText('Incidents 21–40 of 45')).toBeInTheDocument()
    expect(api.last().get('page')).toBe('2')
    expect(currentUrl()).toBe('/history?page=2')
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }))
    expect(await screen.findByText('Incidents 41–45 of 45')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled()
    expect(screen.getByText('Page 3 of 3')).toBeInTheDocument()
  })

  it('UI-T31: changes the page size up to 100 and goes back to page 1', async () => {
    const api = serveIncidents()
    renderPage('/history?page=2')
    await screen.findByText('Incidents 21–40 of 45')
    fireEvent.change(screen.getByRole('combobox', { name: 'Per page' }), { target: { value: '100' } })
    expect(await screen.findByText('Incidents 1–45 of 45')).toBeInTheDocument()
    expect(api.last().get('pageSize')).toBe('100')
    expect(currentUrl()).toBe('/history?pageSize=100')
  })

  it('UI-T31: a changed filter starts again at page 1', async () => {
    serveIncidents()
    renderPage('/history?page=2')
    await screen.findByText('Incidents 21–40 of 45')
    fireEvent.change(severitySelect(), { target: { value: 'High' } })
    await waitFor(() => expect(currentUrl()).toBe('/history?severity=High'))
  })

  it('UI-T31: a bookmarked URL restores the view (round trip)', async () => {
    const api = serveIncidents()
    renderPage('/history?status=Investigating&severity=High&page=2&pageSize=5')
    expect(await screen.findByText('Incidents 6–10 of 11')).toBeInTheDocument()
    expect(statusSelect()).toHaveValue('Investigating')
    expect(severitySelect()).toHaveValue('High')
    expect(screen.getByRole('combobox', { name: 'Per page' })).toHaveValue('5')
    expect(api.last().toString()).toBe('status=Investigating&severity=High&page=2&pageSize=5')
  })

  it('UI-T31: ignores invalid values in the URL and says so', async () => {
    const api = serveIncidents()
    renderPage('/history?status=active&severity=Huge&pageSize=500&page=0')
    await screen.findByRole('table')
    expect(api.last().toString()).toBe('page=1&pageSize=20')
    expect(screen.getByText(/Ignored values that are not valid: status=active, severity=Huge, page=0, pageSize=500/)).toBeInTheDocument()
  })

  it('UI-T31: offers a way back from a page past the end', async () => {
    serveIncidents()
    renderPage('/history?page=9')
    fireEvent.click(await screen.findByRole('button', { name: 'Go to page 1' }))
    expect(await screen.findByText('Incidents 1–20 of 45')).toBeInTheDocument()
  })

  it('keeps screen-reader-only text inside the scrolling table (no sideways page scroll)', async () => {
    // Browser check: an absolutely positioned sr-only span in the last column escaped an unpositioned
    // scroll container and widened the page by 355 px at 375 px.
    renderPage()
    const table = await screen.findByRole('table')
    expect(table.parentElement).toHaveClass('relative', 'overflow-x-auto')
  })

  it('filters by a group of statuses and names it in the filter', async () => {
    const api = serveIncidents()
    renderPage()
    await screen.findByRole('table')
    fireEvent.change(statusSelect(), { target: { value: 'group:human' } })
    await waitFor(() => expect(api.last().getAll('status')).toEqual(['NeedsHumanInvestigation', 'Escalated']))
    expect(currentUrl()).toBe('/history?status=NeedsHumanInvestigation&status=Escalated')
    expect(statusSelect()).toHaveDisplayValue('Needs a person')
  })

  it('names a set of statuses that is no group', async () => {
    const api = serveIncidents()
    renderPage('/history?status=Resolved&status=Escalated&status=Nope')
    await screen.findByRole('table')
    expect(api.last().getAll('status')).toEqual(['Resolved', 'Escalated'])
    expect(statusSelect()).toHaveDisplayValue('Resolved, Escalated')
    expect(screen.getByText(/^Ignored .*status=Nope/)).toBeInTheDocument()
  })

  it('filters by service once there are several', async () => {
    const other = { ...environments[0], id: '5e6d0a2b-0000-4000-8000-000000000299', serviceId: '5e6d0a2b-0000-4000-8000-000000000199', serviceName: 'orders-api' }
    server.use(http.get(api('/environments'), () => HttpResponse.json([...environments, other])))
    const incidents = serveIncidents()
    renderPage()
    const select = await screen.findByRole('combobox', { name: 'Service' })
    fireEvent.change(select, { target: { value: other.serviceId } })
    await waitFor(() => expect(incidents.last().get('serviceId')).toBe(other.serviceId))
    expect(currentUrl()).toBe(`/history?service=${other.serviceId}`)
    expect(select).toHaveDisplayValue('orders-api')
  })

  it('has no service filter for a single service', async () => {
    renderPage()
    await screen.findByRole('table')
    expect(screen.queryByRole('combobox', { name: 'Service' })).not.toBeInTheDocument()
    expect(readHistoryQuery(new URLSearchParams({ service: IDS.service })).service).toBe(IDS.service)
    expect(readHistoryQuery(new URLSearchParams({ service: 'payments' })).ignored).toEqual(['service=payments'])
  })

  it('UI-T31: query helpers round-trip and drop defaults', () => {
    const params = writeHistoryQuery({ status: ['Resolved'], severity: 'Critical', page: 3, pageSize: 50, report: 'INC-7' })
    expect(params.toString()).toBe('status=Resolved&severity=Critical&page=3&pageSize=50&report=INC-7')
    const read = readHistoryQuery(params)
    expect(read).toMatchObject({ status: ['Resolved'], severity: 'Critical', page: 3, pageSize: 50, report: 'INC-7', ignored: [] })
    expect(writeHistoryQuery({ page: 1, pageSize: 20 }).toString()).toBe('')
    expect(readHistoryQuery(writeHistoryQuery({ q: 'pool & more' }))).toMatchObject({ q: 'pool & more', ignored: [] })
    expect(readHistoryQuery(new URLSearchParams({ q: 'x'.repeat(201) }))).toMatchObject({ q: undefined })
  })
})

describe('incident report (UI-T32)', () => {
  // The viewer is a lazy chunk with the Markdown renderer; on a busy machine its first import can
  // take longer than a findBy waits.
  beforeAll(async () => {
    await import('./ReportPanel')
  }, 30_000)

  const unsafe = [
    '# Heading one',
    '## Root cause',
    '- first item',
    '- second item',
    '',
    '```csharp',
    'await using var conn = await pool.OpenAsync();',
    '```',
    '',
    '[Pull request](https://github.com/example-org/sentinel-demo/pull/57)',
    '[bad](javascript:alert(1))',
    '<script>window.__pwned = true</script>',
    '<img src="x" onerror="window.__pwned = true">',
    '<b onclick="window.__pwned = true">bold html</b>',
  ].join('\n')

  function serveReport(body: string | (() => Response)) {
    server.use(
      http.get(api('/incidents/:id/report'), () =>
        typeof body === 'string' ? new HttpResponse(body, { headers: { 'Content-Type': 'text/markdown' } }) : body(),
      ),
    )
  }

  const reportRegion = () => screen.findByRole('region', { name: 'Report for INC-1042' })

  it('UI-T32: opens from the list and keeps the filters in the URL', async () => {
    renderPage('/history?status=Resolved')
    fireEvent.click(await screen.findByRole('link', { name: 'View report for INC-1042' }))
    await reportRegion()
    expect(currentUrl()).toBe('/history?status=Resolved&report=INC-1042')
    fireEvent.click(screen.getByRole('link', { name: 'Close report' }))
    await waitFor(() => expect(currentUrl()).toBe('/history?status=Resolved'))
  })

  it('UI-T32: renders the fixture report: headings, lists and a code block', async () => {
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    expect(await within(region).findByRole('heading', { level: 3, name: /^Incident INC-1042/ })).toBeInTheDocument()
    expect(within(region).getByRole('heading', { level: 4, name: 'Root cause' })).toBeInTheDocument()
    expect(within(region).getAllByRole('list').length).toBeGreaterThan(0)
    expect(region.querySelector('pre code')).toHaveTextContent('await using')
    // Scroll containers are positioned, so sr-only link text cannot widen the page.
    expect(region.querySelector('pre')).toHaveClass('relative', 'overflow-x-auto')
    expect(region.querySelector('pre')!.closest('[role="group"]')).toHaveClass('relative')
  })

  it('UI-T32: links are safe and HTML and scripts stay inert', async () => {
    serveReport(unsafe)
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    await within(region).findByRole('heading', { name: 'Heading one' })
    expect(within(region).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['first item', 'second item'])
    expect(region.querySelector('pre code')).toHaveTextContent('await using var conn')

    const link = within(region).getByRole('link', { name: /^Pull request/ })
    expect(link).toHaveAttribute('href', 'https://github.com/example-org/sentinel-demo/pull/57')
    expect(link).toHaveAttribute('rel', 'noopener noreferrer')
    expect(link).toHaveAttribute('target', '_blank')
    const bad = within(region).getByText('bad').closest('a')
    expect(bad?.getAttribute('href') ?? '').not.toMatch(/javascript:/i)

    expect(region.querySelector('script, img, b, [onerror], [onclick]')).toBeNull()
    expect(region.innerHTML).not.toContain('<script')
    expect((window as { __pwned?: boolean }).__pwned).toBeUndefined()
  })

  it('UI-T32: downloads <incident-ref>-report.md as text/markdown with the report text', async () => {
    let saved: Blob | undefined
    const createObjectURL = vi.fn((blob: Blob) => {
      saved = blob
      return 'blob:report'
    })
    const revokeObjectURL = vi.fn()
    Object.assign(URL, { createObjectURL, revokeObjectURL })
    const clicks: { download: string; href: string }[] = []
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push({ download: this.download, href: this.href })
    })

    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    const button = within(region).getByRole('button', { name: 'Download .md' })
    await waitFor(() => expect(button).toBeEnabled())
    fireEvent.click(button)

    expect(clicks).toEqual([{ download: 'INC-1042-report.md', href: 'blob:report' }])
    expect(saved?.type).toBe('text/markdown')
    expect(await saved!.text()).toBe(incidentReportMarkdown)
    await waitFor(() => expect(revokeObjectURL).toHaveBeenCalledWith('blob:report'))
  })

  it('UI-T32: reports a failed download', async () => {
    Object.assign(URL, {
      createObjectURL: vi.fn(() => {
        throw new Error('quota')
      }),
      revokeObjectURL: vi.fn(),
    })
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    const button = within(region).getByRole('button', { name: 'Download .md' })
    await waitFor(() => expect(button).toBeEnabled())
    fireEvent.click(button)
    expect(await within(region).findByRole('alert')).toHaveTextContent('Could not save the report file.')
  })

  it('says when the report does not exist yet (404) and disables the download', async () => {
    serveReport(() => problem(404, 'Not Found'))
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    expect(await within(region).findByText(/There is no report for INC-1042 yet/)).toBeInTheDocument()
    expect(within(region).getByRole('button', { name: 'Download .md' })).toBeDisabled()
  })

  it('treats an empty report as not ready', async () => {
    serveReport('')
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    expect(await within(region).findByText(/There is no report for INC-1042 yet/)).toBeInTheDocument()
  })

  it('shows a report error with a retry', async () => {
    let calls = 0
    serveReport(() => {
      calls++
      return calls === 1 ? problem(500, 'Server error') : new HttpResponse('# Recovered', { headers: { 'Content-Type': 'text/markdown' } })
    })
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    const alert = await within(region).findByRole('alert')
    expect(alert).toHaveTextContent('Could not load the report.')
    fireEvent.click(within(alert).getByRole('button', { name: 'Retry' }))
    expect(await within(region).findByRole('heading', { name: 'Recovered' })).toBeInTheDocument()
  })

  it('shows the start of a very large report and downloads all of it', async () => {
    const big = `# Big\n\n${'x'.repeat(250_000)}`
    serveReport(big)
    let saved: Blob | undefined
    Object.assign(URL, { createObjectURL: vi.fn((b: Blob) => ((saved = b), 'blob:big')), revokeObjectURL: vi.fn() })
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined)
    renderPage('/history?report=INC-1042')
    const region = await reportRegion()
    expect(await within(region).findByRole('note')).toHaveTextContent('The first 200,000 are shown')
    fireEvent.click(within(region).getByRole('button', { name: 'Download .md' }))
    expect(saved?.size).toBe(big.length)
  })
})
