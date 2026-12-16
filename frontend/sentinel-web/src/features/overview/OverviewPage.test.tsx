import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { delay, http, HttpResponse } from 'msw'
import { MemoryRouter } from 'react-router'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import type { IncidentState, IncidentSummary } from '@/api/generated/model'
import { approver, buildHealth, buildIncidentOverview, buildMetricSeries, detectionRules, incidentSummary, loginResponseFor } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'
import { REFRESH_MS } from '@/lib/refresh'
import { type CreateStream } from '@/realtime/app-incident-stream'
import { overviewEventTypes } from '@/realtime/incident-stream'
import { controllableStream } from '@/test/controllable-stream'
import { hubConnectionDouble } from '@/test/hub-connection-double'
import { SignalRIncidentStream } from '@/realtime/signalr-incident-stream'
import OverviewPage from './OverviewPage'

const api = (path: string) => `*/api/v1${path}`

function incident(n: number, state: IncidentState, severity: IncidentSummary['severity'] = 'High'): IncidentSummary {
  return {
    ...incidentSummary,
    id: `7b1e3c0a-4d2f-4a8e-9b61-${String(n).padStart(12, '0')}`,
    key: `INC-${n}`,
    title: `Incident ${n}`,
    state,
    severity,
    resolvedAt: null,
  }
}

/** Serves the overview of incidents that tests can change, and counts the requests. */
function serveIncidents(items: IncidentSummary[]) {
  const source = { items, requests: 0 }
  server.use(
    http.get(api('/incidents/overview'), () => {
      source.requests += 1
      return HttpResponse.json(buildIncidentOverview(source.items))
    }),
  )
  return source
}

const envelope = (target: IncidentSummary) => ({
  incidentId: target.id,
  incidentKey: target.key,
  sequence: 2,
  occurredAt: '2026-11-28T14:31:06Z',
})

const stateChanged = (target: IncidentSummary, to: IncidentState): IncidentEventEnvelope => ({
  ...envelope(target),
  type: 'IncidentStateChanged',
  payload: { from: target.state, to },
})

function renderPage(createStream: CreateStream = () => controllableStream().stream) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <MemoryRouter>
          <OverviewPage createStream={createStream} />
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const tile = (label: string) => screen.getByText(label, { selector: 'dt' }).nextElementSibling
const breakdown = async () =>
  within(await screen.findByRole('list', { name: 'Cases by status' }))
    .getAllByRole('listitem')
    .map((item) => item.textContent)

// A developer's .env.local must not decide which stream the tests use.
beforeEach(() => {
  vi.stubEnv('VITE_ENABLE_MSW', '')
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(approver)))
  sessionStore.reload()
})

it('lets an Approver report an incident and opens the alert rules of a service', async () => {
  renderPage()
  expect(await screen.findByRole('button', { name: 'Report an incident' })).toBeInTheDocument()
  expect(await screen.findByRole('link', { name: 'Alert rules' })).toHaveAttribute(
    'href',
    `/alert-rules?service=${incidentSummary.serviceId}`,
  )
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllEnvs()
})

describe('rendering', () => {
  it('shows incidents, service health and the chart from the mocked API', async () => {
    renderPage()
    expect(screen.getByRole('heading', { level: 1, name: 'Overview' })).toBeInTheDocument()
    expect((await screen.findAllByRole('link', { name: /INC-1042/ }))[0]).toHaveAttribute('href', '/incidents/INC-1042')
    expect(await screen.findByRole('img', { name: /Error rate/ })).toBeInTheDocument()
    expect(await screen.findByRole('link', { name: 'payments-api' })).toBeInTheDocument()
  })

  it.each([
    ['Healthy', 'text-status-healthy'],
    ['Degraded', 'text-status-degraded'],
    ['Critical', 'text-status-critical'],
  ])('UI-T11: shows %s health as colour and text', async (status, colour) => {
    server.use(
      http.get(api('/services/:id/health'), ({ params }) =>
        HttpResponse.json({
          serviceId: params.id,
          environment: 'production',
          errorRate: 0.003,
          p95Ms: 180,
          poolPct: 14,
          requestRate: 20,
          status,
          simulated: false,
          observedAt: '2026-11-28T14:35:00Z',
        }),
      ),
    )
    renderPage()
    expect(await screen.findByText(status)).toHaveClass(colour)
  })

  it('labels simulated telemetry, and only when the API says it is simulated', async () => {
    server.use(
      http.get(api('/services/:id/metrics'), () =>
        HttpResponse.json({ ...buildMetricSeries('error_rate'), simulated: false }),
      ),
    )
    renderPage()
    await screen.findByText('Latest 60 points')
    // The health card is still simulated; the chart is not.
    expect(await screen.findAllByText('Simulated data')).toHaveLength(1)
  })

  it('explains that simulated health is a fixed snapshot', async () => {
    renderPage()
    expect(
      await screen.findByText(
        'Snapshot 2026-11-28 14:35:00 UTC',
      ),
    ).toBeInTheDocument()
    expect(screen.queryByText(/^Observed/)).not.toBeInTheDocument()
  })

  it('shows no readings for a service that sends no telemetry, instead of reassuring zeros', async () => {
    server.use(
      http.get(api('/services/:id/health'), () =>
        HttpResponse.json({ ...buildHealth('production'), errorRate: 0, p95Ms: 0, poolPct: 0, requestRate: 0, status: 'Unknown' }),
      ),
    )
    renderPage()
    expect(await screen.findByText('No data')).toBeInTheDocument()
    expect(screen.getByText('Errors').nextElementSibling).toHaveTextContent('–')
    expect(screen.getByText('Pool').nextElementSibling).toHaveTextContent('–')
  })

  it('shows the observation time of real health', async () => {
    server.use(
      http.get(api('/services/:id/health'), () =>
        HttpResponse.json({
          ...buildHealth('production'),
          simulated: false,
          observedAt: '2026-12-01T09:15:30Z',
        }),
      ),
    )
    renderPage()
    expect(await screen.findByText('Observed 2026-12-01 09:15:30 UTC')).toBeInTheDocument()
    expect(screen.queryByText(/^Snapshot/)).not.toBeInTheDocument()
  })
})

describe('incident counts', () => {
  it('UI-T12: match the API data, with a labelled breakdown per status', async () => {
    serveIncidents([
      incident(1, 'Investigating', 'Critical'),
      incident(2, 'Investigating'),
      incident(3, 'AwaitingApproval', 'Critical'),
      incident(4, 'CIRunning'),
      incident(5, 'Resolved', 'Critical'),
      incident(6, 'Closed'),
    ])
    renderPage()

    expect(await breakdown()).toEqual([
      'Investigating2',
      'Awaiting approval1',
      'CI running1',
      'Closed1',
      'Resolved1',
    ])
    expect(tile('Active incidents')).toHaveTextContent(/^4$/)
    expect(tile('Critical active')).toHaveTextContent(/^2$/)
    expect(tile('Awaiting approval')).toHaveTextContent(/^1$/)
    expect(tile('Resolved or closed')).toHaveTextContent(/^2$/)
  })

  it('PL-24: counts thousands of incidents from one request, and lists the newest five', async () => {
    const source = serveIncidents(Array.from({ length: 2300 }, (_, i) => incident(i + 1, 'Investigating')))
    let listReads = 0
    server.use(
      http.get(api('/incidents'), () => {
        listReads += 1
        return new HttpResponse(null, { status: 500 })
      }),
    )
    const neverConnects = controllableStream()
    neverConnects.stream.start.mockReturnValue(new Promise(() => undefined))
    renderPage(() => neverConnects.stream)
    expect(await breakdown()).toEqual(['Investigating2300'])
    expect(within(screen.getByRole('list', { name: 'Recent cases' })).getAllByRole('listitem')).toHaveLength(5)
    expect(source.requests).toBe(1)
    expect(listReads).toBe(0)
  })
})

describe('error-rate chart', () => {
  it('UI-T13: renders the latest 60 points and the threshold line', async () => {
    renderPage()
    expect(await screen.findAllByTestId('error-rate-bar')).toHaveLength(60)
    expect(await screen.findByText('Alert threshold 10.0%')).toBeInTheDocument()
    // Highest value 49.96% gives a 0-60% axis, so 10% sits 5/6 of the way down.
    expect(Number(screen.getByTestId('threshold-line').getAttribute('data-y'))).toBeCloseTo(83.33, 1)
    expect(screen.getByRole('img', { name: /14:20:15 to 14:35:00 UTC/ })).toBeInTheDocument()
  })

  it('takes the threshold from the detection rule', async () => {
    server.use(
      http.get(api('/services/:id/detection-rules'), () =>
        HttpResponse.json([{ ...detectionRules[0], threshold: 0.25 }]),
      ),
    )
    renderPage()
    expect(await screen.findByText('Alert threshold 25.0%')).toBeInTheDocument()
  })

  it('draws no threshold when the rule is disabled, and says so', async () => {
    server.use(
      http.get(api('/services/:id/detection-rules'), () =>
        HttpResponse.json([{ ...detectionRules[0], enabled: false }]),
      ),
    )
    renderPage()
    expect(await screen.findByText(/No error-rate alert rule is enabled/)).toBeInTheDocument()
    await screen.findByTestId('error-rate-series')
    expect(screen.queryByTestId('threshold-line')).not.toBeInTheDocument()
  })

  it('does not pad a short series', async () => {
    const series = buildMetricSeries('error_rate')
    server.use(
      http.get(api('/services/:id/metrics'), () =>
        HttpResponse.json({ ...series, points: series.points.slice(0, 12) }),
      ),
    )
    renderPage()
    expect(await screen.findByText('Only 12 of 60 points available')).toBeInTheDocument()
    expect(screen.getAllByTestId('error-rate-bar')).toHaveLength(12)
  })

  it('lets the keyboard inspect a point', async () => {
    renderPage()
    const slider = await screen.findByRole('slider', { name: 'Inspect error rate point' })
    expect(slider).toHaveAttribute('aria-valuetext', '14:35:00 UTC, 0.4%')
    fireEvent.change(slider, { target: { value: '0' } })
    expect(slider).toHaveAttribute('aria-valuetext', expect.stringContaining('14:20:15 UTC'))
  })
})

describe('loading, empty and error states', () => {
  it('shows loading states while requests are pending', async () => {
    const forever = async () => {
      await delay('infinite')
      return HttpResponse.json([])
    }
    server.use(http.get(api('/incidents/overview'), forever), http.get(api('/environments'), forever))
    renderPage()
    expect(screen.getByText('Loading incidents…')).toBeInTheDocument()
    expect(screen.getByText('Loading services…')).toBeInTheDocument()
  })

  it('shows empty states', async () => {
    serveIncidents([])
    server.use(http.get(api('/environments'), () => HttpResponse.json([])))
    renderPage()
    expect(await screen.findByText('All quiet on the beat. No incidents recorded yet.')).toBeInTheDocument()
    expect(tile('Active incidents')).toHaveTextContent(/^0$/)
    expect(await screen.findByText('No services on patrol yet.')).toBeInTheDocument()
  })

  it('shows an empty chart state', async () => {
    server.use(
      http.get(api('/services/:id/metrics'), () =>
        HttpResponse.json({ ...buildMetricSeries('error_rate'), points: [] }),
      ),
    )
    renderPage()
    expect(await screen.findByText('No error-rate data for this period.')).toBeInTheDocument()
  })

  it('shows an error for one section, keeps the others, and recovers on retry', async () => {
    server.use(http.get(api('/incidents/overview'), () => new HttpResponse(null, { status: 503 }), { once: true }))
    renderPage()
    const alert = await screen.findByText('Could not load incidents.')
    expect(await screen.findByTestId('error-rate-series')).toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }))
    expect(await breakdown()).toEqual(['Resolved1'])
    expect(alert).not.toBeInTheDocument()
  })

  it('groups every service figure directly under its description list (axe definition-list)', async () => {
    renderPage()
    await screen.findByTestId('error-rate-series')
    const terms = document.querySelectorAll('dt, dd')
    expect(terms.length).toBeGreaterThan(0)
    for (const term of terms) {
      const parent = term.parentElement
      expect(parent?.tagName === 'DL' || (parent?.tagName === 'DIV' && parent.parentElement?.tagName === 'DL')).toBe(true)
    }
  })

  it('keeps the chart when only the threshold fails to load', async () => {
    server.use(http.get(api('/services/:id/detection-rules'), () => new HttpResponse(null, { status: 503 })))
    renderPage()
    expect(await screen.findByText('Could not load the alert threshold.')).toBeInTheDocument()
    expect(await screen.findByTestId('error-rate-series')).toBeInTheDocument()
  })
})

describe('live updates', () => {
  async function renderLive(items: IncidentSummary[]) {
    const source = serveIncidents(items)
    const control = controllableStream()
    const view = renderPage(() => control.stream)
    await screen.findByText('Live updates on')
    // The initial load, then the catch-up read after joining the group.
    await waitFor(() => expect(source.requests).toBe(2))
    await act(() => delay(20))
    return { ...control, ...view, source }
  }

  it('subscribes to the overview event types only', async () => {
    const { stream, subscriptions } = await renderLive([incident(1, 'Detected')])
    expect(stream.joinOverview).toHaveBeenCalledTimes(1)
    expect(stream.joinIncident).not.toHaveBeenCalled()
    expect(subscriptions().sort()).toEqual([...overviewEventTypes, 'connection', 'reconnected'].sort())
  })

  it('applies a state change without refetching', async () => {
    const target = incident(1, 'Detected')
    const { emit, source } = await renderLive([target])
    await emit('IncidentStateChanged', stateChanged(target, 'AwaitingApproval'))
    await waitFor(async () => expect(await breakdown()).toEqual(['Awaiting approval1']))
    expect(tile('Awaiting approval')).toHaveTextContent(/^1$/)
    expect(source.requests).toBe(2)
  })

  it('PL-24: moves one incident between the counts and leaves the others alone', async () => {
    const target = incident(1, 'Investigating')
    const { emit, source } = await renderLive([target, incident(2, 'Investigating'), incident(3, 'Diagnosing', 'Critical')])
    await emit('IncidentStateChanged', stateChanged(target, 'Diagnosing'))
    await waitFor(async () => expect(await breakdown()).toEqual(['Diagnosing2', 'Investigating1']))
    expect(tile('Active incidents')).toHaveTextContent(/^3$/)
    expect(tile('Critical active')).toHaveTextContent(/^1$/)
    expect(source.requests).toBe(2)
  })

  it('PL-24: reads the counts again when an incident outside the newest five changes', async () => {
    const older = { ...incident(9, 'Investigating'), startedAt: '2026-11-01T00:00:00Z' }
    const { emit, source } = await renderLive([...Array.from({ length: 5 }, (_, i) => incident(i + 1, 'Resolved')), older])
    source.items = source.items.map((item) => (item.id === older.id ? { ...older, state: 'AwaitingApproval' } : item))
    await emit('IncidentStateChanged', stateChanged(older, 'AwaitingApproval'))
    await waitFor(async () => expect(await breakdown()).toEqual(['Resolved5', 'Awaiting approval1']))
    expect(source.requests).toBe(3)
  })

  it('moves a resolved incident out of the active count', async () => {
    const target = incident(1, 'VerifyingRecovery', 'Critical')
    const { emit } = await renderLive([target])
    expect(tile('Critical active')).toHaveTextContent(/^1$/)
    await emit('IncidentResolved', {
      ...envelope(target),
      type: 'IncidentResolved',
      payload: { resolvedAt: '2026-11-28T14:52:40Z', durationSeconds: 1295 },
    })
    await waitFor(() => expect(tile('Critical active')).toHaveTextContent(/^0$/))
    expect(tile('Resolved or closed')).toHaveTextContent(/^1$/)
  })

  it('refetches when a new incident is detected', async () => {
    const fresh = incident(2, 'Detected', 'Critical')
    const { emit, source } = await renderLive([incident(1, 'Resolved')])
    source.items = [fresh, ...source.items]
    await emit('IncidentDetected', {
      ...envelope(fresh),
      type: 'IncidentDetected',
      payload: {
        incidentId: fresh.id,
        serviceId: fresh.serviceId,
        severity: 'Critical',
        rule: 'ErrorRate > 10% (2 windows)',
        triggeringValue: 0.428,
      },
    })
    expect((await screen.findAllByRole('link', { name: /INC-2/ }))[0]).toBeInTheDocument()
    expect(tile('Critical active')).toHaveTextContent(/^1$/)
  })

  it.each(['IncidentEscalated', 'reconnected'])('refetches on %s', async (key) => {
    const { emit, reconnected, source } = await renderLive([incident(1, 'Investigating')])
    source.items = [incident(1, 'Escalated')]
    await (key === 'reconnected' ? reconnected() : emit(key))
    await waitFor(async () => expect(await breakdown()).toEqual(['Escalated1']))
  })

  it('unsubscribes and stops the stream on unmount', async () => {
    const { stream, subscriptions, unmount } = await renderLive([incident(1, 'Detected')])
    expect(stream.stop).not.toHaveBeenCalled()
    unmount()
    expect(subscriptions()).toEqual([])
    expect(stream.stop).toHaveBeenCalledTimes(1)
  })

  it('stops a stream that is still connecting on unmount, and never joins', async () => {
    serveIncidents([incident(1, 'Detected')])
    const { stream, subscriptions } = controllableStream()
    let connected = () => {}
    stream.start.mockReturnValue(new Promise((resolve) => (connected = () => resolve(undefined))))
    const { unmount } = renderPage(() => stream)
    await waitFor(() => expect(stream.start).toHaveBeenCalled())
    unmount()
    await act(async () => connected())
    expect(stream.stop).toHaveBeenCalledTimes(1)
    expect(stream.joinOverview).not.toHaveBeenCalled()
    expect(subscriptions()).toEqual([])
  })

  it('replays INC-1042 through the fake stream when MSW is enabled', async () => {
    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(
      <QueryClientProvider client={queryClient}>
        <AuthProvider>
          <MemoryRouter>
            <OverviewPage />
          </MemoryRouter>
        </AuthProvider>
      </QueryClientProvider>,
    )
    // The REST mock says Resolved; only the replayed event can produce Investigating.
    await waitFor(async () => expect(await breakdown()).toEqual(['Investigating1']), { timeout: 3000 })
    expect(tile('Active incidents')).toHaveTextContent(/^1$/)
  })

  it('says so and polls when there is no stream, instead of using the fake one', async () => {
    // Testing Library's waitFor uses setInterval too, so this test waits with real timeouts instead.
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    const source = serveIncidents([incident(1, 'Investigating')])
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(
      <QueryClientProvider client={queryClient}>
        <AuthProvider>
          <MemoryRouter>
            <OverviewPage />
          </MemoryRouter>
        </AuthProvider>
      </QueryClientProvider>,
    )
    await act(() => delay(200))
    expect(screen.getByText('Live updates unavailable, refreshing every 30 s')).toBeInTheDocument()
    source.items = [incident(1, 'Resolved')]
    await act(() => vi.advanceTimersByTimeAsync(REFRESH_MS.fallback))
    await act(() => delay(200))
    expect(tile('Resolved or closed')).toHaveTextContent(/^1$/)
  })
})

describe('UI-T33: disconnect and reconnect', () => {
  /** Counts reads of the environment and service endpoints, which the overview group does not cover. */
  function countPanelReads() {
    const counts = { environments: 0, services: 0 }
    const listener = ({ request }: { request: Request }) => {
      const path = new URL(request.url).pathname
      if (path.endsWith('/environments')) counts.environments += 1
      if (path.includes('/services/')) counts.services += 1
    }
    server.events.on('request:start', listener)
    return { counts, stop: () => server.events.removeListener('request:start', listener) }
  }

  async function renderLive() {
    const source = serveIncidents([incident(1, 'Investigating')])
    const control = controllableStream()
    renderPage(() => control.stream)
    await screen.findByText('Live updates on')
    await screen.findByTestId('error-rate-series')
    await waitFor(() => expect(source.requests).toBe(2))
    return { ...control, source }
  }

  it('shows disconnected, then reconnecting, then synced, and never claims live in between', async () => {
    const { connection, reconnected } = await renderLive()
    await connection('disconnected')
    expect(screen.getByText(/Live updates disconnected/)).not.toHaveClass('sr-only')
    expect(screen.queryByText('Live updates on')).not.toBeInTheDocument()

    await connection('reconnecting')
    expect(screen.getByText('Reconnecting to live updates…')).not.toHaveClass('sr-only')
    // The hub is back but the gap is not filled yet: still not synced, not live.
    await connection('connected')
    expect(screen.getByText('Reconnecting to live updates…')).toBeInTheDocument()

    await reconnected()
    expect(screen.getByText('Reconnected. Missed updates have been loaded.')).not.toHaveClass('sr-only')
    expect(screen.queryByText('Live updates on')).not.toBeInTheDocument()
  })

  it('re-reads incidents, environments and services after a reconnect', async () => {
    const { connection, reconnected, source } = await renderLive()
    const reads = countPanelReads()
    try {
      source.items = [incident(1, 'Escalated')]
      await connection('disconnected')
      await connection('reconnecting')
      await reconnected()
      await waitFor(async () => expect(await breakdown()).toEqual(['Escalated1']))
      await waitFor(() => expect(reads.counts.environments).toBeGreaterThan(0))
      await waitFor(() => expect(reads.counts.services).toBeGreaterThan(0))
    } finally {
      reads.stop()
    }
  })

  it('falls back to polling when the missed events could not be read back', async () => {
    const { connection, reconnected } = await renderLive()
    await connection('disconnected')
    await reconnected(false)
    expect(screen.getByText('Live updates unavailable, refreshing every 30 s')).toBeInTheDocument()
  })

  it('ignores connection changes after leaving the page', async () => {
    const source = serveIncidents([incident(1, 'Investigating')])
    const control = controllableStream()
    const view = renderPage(() => control.stream)
    await screen.findByText('Live updates on')
    view.unmount()
    expect(control.subscriptions()).toEqual([])
    await control.reconnected()
    expect(source.requests).toBeLessThanOrEqual(2)
  })
})

describe('UI-17: the SignalR stream on the Overview', () => {
  function signalR() {
    const hub = hubConnectionDouble()
    const stream = new SignalRIncidentStream({
      hubUrl: 'http://localhost:8080/hubs/incidents',
      accessTokenFactory: () => 'test-token',
      createConnection: hub.create,
      onError: () => undefined,
    })
    return { hub, stream }
  }

  it('joins the overview group, applies a pushed event, and stops the connection on unmount', async () => {
    const target = incident(1, 'Detected')
    serveIncidents([target])
    const { hub, stream } = signalR()
    const view = renderPage(() => stream)
    await screen.findByText('Live updates on')
    expect(hub.invocations.map((i) => i.method)).toEqual(['JoinOverview'])
    await act(async () => hub.send('overview', stateChanged(target, 'Investigating')))
    await waitFor(async () => expect(await breakdown()).toEqual(['Investigating1']))
    view.unmount()
    expect(hub.connection.stop).toHaveBeenCalledTimes(1)
  })

  it('shows reconnecting while the first connection is retried, then live once it is up', async () => {
    serveIncidents([incident(1, 'Investigating')])
    const hub = hubConnectionDouble()
    hub.control.startError = new Error('Failed to fetch')
    const stream = new SignalRIncidentStream({
      hubUrl: 'http://localhost:8080/hubs/incidents',
      accessTokenFactory: () => 'test-token',
      createConnection: hub.create,
      reconnectDelaysMs: [0, 100],
      onError: () => undefined,
    })
    renderPage(() => stream)
    expect(await screen.findByText('Reconnecting to live updates…')).toBeInTheDocument()
    await act(() => delay(50))
    expect(screen.queryByText('Live updates on')).not.toBeInTheDocument()
    expect(hub.invocations).toEqual([])

    hub.control.startError = undefined
    expect(await screen.findByText('Live updates on')).toBeInTheDocument()
    expect(hub.invocations.map((i) => i.method)).toEqual(['JoinOverview'])
    expect(screen.queryByText(/Reconnected/)).not.toBeInTheDocument()
  })

  it('shows reconnecting, then polls every 30 s once SignalR gives up', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    const source = serveIncidents([incident(1, 'Investigating')])
    const { hub, stream } = signalR()
    renderPage(() => stream)
    await screen.findByText('Live updates on')
    await waitFor(() => expect(source.requests).toBe(2))

    await act(async () => hub.drop())
    expect(screen.getByText('Reconnecting to live updates…')).toBeInTheDocument()
    await act(async () => hub.close())
    expect(screen.getByText('Live updates disconnected, refreshing every 30 s')).toBeInTheDocument()
    expect(screen.queryByText('Live updates on')).not.toBeInTheDocument()

    source.items = [incident(1, 'Resolved')]
    await act(() => vi.advanceTimersByTimeAsync(REFRESH_MS.fallback))
    await act(() => delay(200))
    expect(source.requests).toBe(3)
    expect(tile('Resolved or closed')).toHaveTextContent(/^1$/)
    expect(screen.getByText('Live updates unavailable, refreshing every 30 s')).toBeInTheDocument()
  })
})

describe('UI-T35: heading structure', () => {
  it('gives every Overview section a heading below the page title', async () => {
    serveIncidents([incident(1, 'Investigating')])
    renderPage()
    await screen.findByTestId('error-rate-series')
    await screen.findByRole('list', { name: 'Recent cases' })
    const outline = screen.getAllByRole('heading').map((h) => `${h.tagName} ${h.textContent}`)
    expect(outline).toEqual([
      'H1 Overview',
      'H2 Incident counts',
      'H2 Service status',
      'H3 payments-api',
      'H3 Error rate',
      'H2 Cases',
      'H3 Cases by status',
      'H3 Recent cases',
    ])
    for (const name of ['Incident counts', 'Service status', 'Cases']) {
      expect(screen.getByRole('region', { name })).toBeInTheDocument()
    }
  })
})
