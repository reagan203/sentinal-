import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { delay, http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes } from 'react-router'
import type { Evidence } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { buildTimeline, evidence, findings, IDS, incidentDetail, remediation } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import { REFRESH_MS } from '@/lib/refresh'
import { type CreateStream } from '@/realtime/app-incident-stream'
import { createIncidentStream } from '@/realtime/create-incident-stream'
import { parseIncidentEvent, type IncidentEventEnvelope } from '@/realtime/events.schema'
import { controllableStream } from '@/test/controllable-stream'
import { hubConnectionDouble } from '@/test/hub-connection-double'
import { SignalRIncidentStream } from '@/realtime/signalr-incident-stream'
import InvestigationPage from './InvestigationPage'

const api = (path: string) => `*/api/v1${path}`
const recorded = buildTimeline().map(parseIncidentEvent)
const bySequence = (sequence: number) => recorded[sequence - 1]

function escalated(sequence: number, reason = 'Retries exhausted'): IncidentEventEnvelope {
  return {
    ...bySequence(1),
    sequence,
    type: 'IncidentEscalated',
    payload: { reason, lastState: 'ValidationFailed' },
  }
}

function stateChanged(
  sequence: number,
  from: 'Diagnosing' | 'ValidationFailed' | 'Escalated',
  to: 'NeedsHumanInvestigation' | 'Escalated' | 'Closed' | 'DeployingStaging',
  reason: string | null = null,
): IncidentEventEnvelope {
  return { ...bySequence(1), sequence, type: 'IncidentStateChanged', payload: { from, to, reason } }
}

function page(createStream?: CreateStream, path = '/incidents/INC-1042') {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return (
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/incidents/:incidentId" element={<InvestigationPage createStream={createStream} />} />
        </Routes>
      </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>
  )
}

async function renderLive() {
  const control = controllableStream()
  const view = render(page(() => control.stream))
  await screen.findByText('Live updates on')
  await screen.findByRole('list', { name: /^Metrics/ })
  await screen.findByRole('list', { name: 'Ranked hypotheses' })
  const send = async (...events: IncidentEventEnvelope[]) => {
    for (const event of events) await control.emit('any', event)
  }
  return { ...control, ...view, send }
}

const timelineItems = () =>
  within(screen.getByRole('list', { name: 'Incident timeline' }))
    .getAllByRole('listitem')
    .map((item) => item.textContent)
const evidenceButton = (name: RegExp) =>
  within(screen.getByText('Evidence locker', { selector: 'div' }).parentElement!.parentElement!).getByRole('button', { name })

/** waitFor for tests that fake setInterval, which waitFor itself needs. */
async function eventually(assertion: () => void, attemptsLeft = 60): Promise<void> {
  try {
    assertion()
  } catch (error) {
    if (attemptsLeft === 0) throw error
    await act(() => delay(25))
    await eventually(assertion, attemptsLeft - 1)
  }
}

// A developer's .env.local must not decide which stream the tests use.
beforeEach(() => {
  vi.stubEnv('VITE_ENABLE_MSW', '')
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllEnvs()
})

describe('summary', () => {
  it('shows the incident and its current status', async () => {
    await renderLive()
    expect(screen.getByRole('heading', { level: 2, name: /INC-1042: payments-api error rate/ })).toBeInTheDocument()
    expect(screen.getByText('Critical')).toBeInTheDocument()
    expect(screen.getByText('Resolved', { selector: 'span' })).toBeInTheDocument()
    expect(screen.getByText('2026-11-28 14:52:40 UTC')).toBeInTheDocument()
  })

  it('follows the status in the timeline', async () => {
    const { send } = await renderLive()
    await send(bySequence(1), bySequence(2))
    expect(screen.getByText('Investigating', { selector: 'span' })).toBeInTheDocument()
    expect(screen.getByText('Not resolved')).toBeInTheDocument()
  })
})

describe('proposed fix', () => {
  const fixLink = () => screen.queryByRole('link', { name: 'View proposed fix' })
  const remediationGenerated = () => recorded.find((event) => event.type === 'RemediationGenerated')!

  it('links to the incident\'s latest fix', async () => {
    await renderLive()
    expect(await screen.findByRole('link', { name: 'View proposed fix' })).toHaveAttribute(
      'href',
      `/remediations/${remediation.id}`,
    )
  })

  it('appears when the stream announces a fix', async () => {
    let fixes: (typeof remediation)[] = []
    server.use(http.get(api('/incidents/:id/remediations'), () => HttpResponse.json(fixes)))
    const { send } = await renderLive()
    expect(fixLink()).not.toBeInTheDocument()

    fixes = [remediation]
    await send(remediationGenerated())
    expect(await screen.findByRole('link', { name: 'View proposed fix' })).toHaveAttribute(
      'href',
      `/remediations/${remediation.id}`,
    )
  })

  it('waits for the replay to reach the fix when running on mock data', async () => {
    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    // Not renderLive: on mock data the evidence it waits for stays hidden until the replay collects it.
    const control = controllableStream()
    render(page(() => control.stream))
    await screen.findByText('Live updates on')
    await screen.findByRole('heading', { level: 2, name: /INC-1042/ })
    expect(fixLink()).not.toBeInTheDocument()

    await control.emit('any', remediationGenerated())
    expect(await screen.findByRole('link', { name: 'View proposed fix' })).toBeInTheDocument()
  })
})

describe('live timeline', () => {
  it('UI-T14: appends agent events as they arrive', async () => {
    const { send } = await renderLive()
    expect(screen.getByText('No events yet.')).toBeInTheDocument()

    await send(bySequence(4))
    expect(timelineItems()).toEqual([expect.stringContaining('Investigation agent started')])
    await send(bySequence(15))
    expect(timelineItems()).toEqual([
      expect.stringContaining('Investigation agent started'),
      expect.stringContaining('Investigation agent completed'),
    ])
  })

  it('shows a duplicated event once and orders events by sequence', async () => {
    const { send } = await renderLive()
    await send(bySequence(3), bySequence(1), bySequence(3))
    expect(timelineItems()).toEqual([
      expect.stringContaining('Incident detected'),
      expect.stringContaining('Investigation started'),
    ])
  })

  it('joins only this incident, by UUID', async () => {
    const { stream } = await renderLive()
    expect(stream.joinIncident).toHaveBeenCalledTimes(1)
    expect(stream.joinIncident).toHaveBeenCalledWith(IDS.incident)
    expect(stream.joinOverview).not.toHaveBeenCalled()
  })

  it('unsubscribes and stops the stream on unmount', async () => {
    const { stream, subscriptions, unmount } = await renderLive()
    expect(subscriptions().sort()).toEqual(['any', 'connection', 'reconnected'])
    unmount()
    expect(subscriptions()).toEqual([])
    expect(stream.stop).toHaveBeenCalledTimes(1)
  })

  it('replays INC-1042 with the fake stream, revealing evidence only once it is collected', async () => {
    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    render(page())
    expect(await screen.findByText('No evidence collected yet.')).toBeInTheDocument()
    expect(await screen.findByText('No hypotheses yet.')).toBeInTheDocument()
    expect(await screen.findByRole('list', { name: 'Metrics (1)' }, { timeout: 4000 })).toBeInTheDocument()
    expect(screen.queryByRole('list', { name: /^Commits/ })).not.toBeInTheDocument()
  })

  it('recovers events missed during an interruption from the timeline API', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    const settle = (ms = 0) =>
      act(async () => {
        await vi.advanceTimersByTimeAsync(ms)
        // Let MSW answer: setImmediate is not faked.
        for (let i = 0; i < 20; i += 1) await new Promise((resolve) => setImmediate(resolve))
        await vi.advanceTimersByTimeAsync(0)
      })
    const stream = createIncidentStream('fake')
    render(page(() => stream))
    for (let i = 0; i < 5; i += 1) await settle()
    await settle(1000)
    expect(timelineItems()).toHaveLength(4)

    stream.simulateInterruption()
    await settle(2100)
    expect(timelineItems()).toHaveLength(4)

    void stream.simulateReconnect()
    for (let i = 0; i < 5; i += 1) await settle()
    expect(timelineItems()).toHaveLength(10)
  })

  it('UI-T33: shows the reconnect states and re-reads the incident after a synced reconnect', async () => {
    const { connection, reconnected, send } = await renderLive()
    await send(bySequence(1))
    await connection('disconnected')
    expect(screen.getByText(/Live updates disconnected/)).toBeInTheDocument()
    await connection('reconnecting')
    expect(screen.getByText('Reconnecting to live updates…')).toBeInTheDocument()
    // Recovered events arrive before onReconnected; one overlaps an event already shown.
    await send(bySequence(1), bySequence(2), bySequence(3))
    await reconnected()
    expect(screen.getByText('Reconnected. Missed updates have been loaded.')).toBeInTheDocument()
    expect(screen.queryByText('Live updates on')).not.toBeInTheDocument()
    expect(timelineItems()).toHaveLength(3)
  })

  it('UI-T33: polls the timeline after a reconnect that could not recover the gap', async () => {
    const { connection, reconnected } = await renderLive()
    await connection('disconnected')
    await reconnected(false)
    expect(screen.getByText('Live updates unavailable, refreshing every 30 s')).toBeInTheDocument()
  })

  it('UI-T33: recovers the gap through the fake stream with afterSequence and no duplicates', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    const settle = async (ms = 0) => {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(ms)
        for (let i = 0; i < 20; i += 1) await new Promise((resolve) => setImmediate(resolve))
        await vi.advanceTimersByTimeAsync(0)
      })
    }
    const afters: string[] = []
    server.events.on('request:start', ({ request }) => {
      const url = new URL(request.url)
      if (url.pathname.endsWith('/timeline')) afters.push(url.searchParams.get('afterSequence') ?? 'none')
    })
    const stream = createIncidentStream('fake')
    render(page(() => stream))
    for (let i = 0; i < 5; i += 1) await settle()
    await settle(1000)
    expect(timelineItems()).toHaveLength(4)

    stream.simulateInterruption()
    await settle()
    expect(screen.getByText(/Live updates disconnected/)).toBeInTheDocument()
    await settle(2100)
    void stream.simulateReconnect()
    for (let i = 0; i < 5; i += 1) await settle()
    expect(afters.at(-1)).toBe('4')
    expect(timelineItems()).toHaveLength(10)
    expect(screen.getByText('Reconnected. Missed updates have been loaded.')).toBeInTheDocument()
    server.events.removeAllListeners('request:start')
  })

  it('UI-17: joins the incident over SignalR, shows pushed events, and leaves no connection behind', async () => {
    const hub = hubConnectionDouble()
    const stream = new SignalRIncidentStream({
      hubUrl: 'http://localhost:8080/hubs/incidents',
      accessTokenFactory: () => 'test-token',
      createConnection: hub.create,
      fetchTimeline: async () => [],
      onError: () => undefined,
    })
    const view = render(page(() => stream))
    await screen.findByText('Live updates on')
    expect(hub.invocations.map((i) => [i.method, i.args])).toEqual([['JoinIncident', [IDS.incident]]])
    await act(async () => hub.send(`incident:${IDS.incident}`, bySequence(1)))
    expect(timelineItems()).toEqual([expect.stringContaining('Incident detected')])
    view.unmount()
    expect(hub.connection.stop).toHaveBeenCalledTimes(1)
  })

  it('polls the timeline API when there is no stream', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    let events = recorded.slice(0, 2)
    server.use(http.get(api('/incidents/:id/timeline'), () => HttpResponse.json(events)))
    render(page())
    await eventually(() => expect(timelineItems()).toHaveLength(2))
    expect(screen.getByText('Live updates unavailable, refreshing every 30 s')).toBeInTheDocument()

    events = recorded.slice(0, 4)
    await act(() => vi.advanceTimersByTimeAsync(REFRESH_MS.fallback))
    await eventually(() => expect(timelineItems()).toHaveLength(4))
  })

  it('reports timeline events it cannot read instead of hiding them', async () => {
    server.use(
      http.get(api('/incidents/:id/timeline'), () =>
        HttpResponse.json([recorded[0], { ...recorded[1], type: 'SomethingNew' }]),
      ),
    )
    render(page())
    expect(await screen.findByText('1 timeline event could not be read.')).toBeInTheDocument()
    expect(timelineItems()).toHaveLength(1)
  })
})

describe('evidence', () => {
  it('UI-T15: groups evidence by type', async () => {
    await renderLive()
    const groups = screen
      .getAllByRole('heading', { level: 3 })
      .map((heading) => heading.textContent)
      .filter((text) => /\(\d+\)/.test(text ?? ''))
    expect(groups).toEqual([
      'Metrics (4)',
      'Logs (3)',
      'Traces (2)',
      'Deployments (1)',
      'Commits (1)',
      'Code references (1)',
    ])
    expect(
      within(screen.getByRole('list', { name: 'Traces (2)' })).getAllByRole('listitem')[0],
    ).toHaveTextContent('db.connect spans > 15 s in 28 of 30 slow traces')
  })

  it('shows the details of selected evidence, and deselects it', async () => {
    const item: Evidence = {
      ...evidence[0],
      type: 'Log',
      source: 'postgres:TelemetryLogs',
      content: { query: 'pool exhausted', count: 312, window: { minutes: 5 } },
    }
    server.use(http.get(api('/incidents/:id/evidence'), () => HttpResponse.json([item])))
    render(page(() => controllableStream().stream))
    // Content without a summary gets a neutral title, not an invented one.
    const button = await screen.findByRole('button', { name: /^Log from postgres:TelemetryLogs/ })
    expect(screen.queryByText('312')).not.toBeInTheDocument()

    fireEvent.click(button)
    expect(button).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByText('312')).toBeInTheDocument()
    expect(screen.getByText(/"minutes": 5/)).toBeInTheDocument()

    fireEvent.click(button)
    expect(button).toHaveAttribute('aria-pressed', 'false')
  })

  it('refetches evidence when an event announces an item it does not have', async () => {
    let items = evidence.slice(0, 1)
    let requests = 0
    server.use(
      http.get(api('/incidents/:id/evidence'), () => {
        requests += 1
        return HttpResponse.json(items)
      }),
    )
    const { send } = await renderLive()
    await send(bySequence(5))
    await act(() => delay(50))
    expect(requests).toBe(1)

    items = evidence.slice(0, 2)
    await send(bySequence(6))
    expect(await screen.findByRole('list', { name: 'Metrics (2)' })).toBeInTheDocument()
    expect(requests).toBe(2)
  })
})

describe('hypotheses', () => {
  const hypotheses = async () =>
    within(await screen.findByRole('list', { name: 'Ranked hypotheses' }))
      .getAllByRole('listitem')
      .filter((item) => item.closest('ol') === item.parentElement)

  it('UI-T16: are sorted by confidence, with bars and evidence chips', async () => {
    server.use(http.get(api('/incidents/:id/findings'), () => HttpResponse.json([...findings].reverse())))
    await renderLive()
    const items = await hypotheses()
    expect(items.map((item) => within(item).getByRole('meter').getAttribute('aria-valuenow'))).toEqual([
      '91',
      '22',
      '8',
    ])
    expect(items[0]).toHaveTextContent('DB connections are not released in ProcessPaymentAsync')
    expect(within(items[0]).getAllByRole('button')).toHaveLength(3)
    // Conclusions are shown separately, not ranked as hypotheses.
    expect(screen.getByRole('region', { name: 'Root cause' })).toHaveTextContent('introduced in 9c41e2d')
    expect(screen.getByRole('region', { name: 'Code location' })).toBeInTheDocument()
  })

  it('UI-T17: clicking an evidence chip highlights and focuses that evidence', async () => {
    await renderLive()
    const [top] = await hypotheses()
    const chip = within(top).getByRole('button', { name: /^Log: 312 x/ })
    const target = evidenceButton(/^312 x/)
    expect(target).toHaveAttribute('aria-pressed', 'false')

    fireEvent.click(chip)
    expect(target).toHaveAttribute('aria-pressed', 'true')
    expect(target.closest('li')).toHaveClass('border-ring')
    expect(target).toHaveFocus()
    expect(chip).toHaveAttribute('aria-pressed', 'true')

    const other = evidenceButton(/^pool_usage_pct/)
    fireEvent.click(within(top).getByRole('button', { name: /^Metric: pool_usage_pct/ }))
    expect(other).toHaveAttribute('aria-pressed', 'true')
    expect(target).toHaveAttribute('aria-pressed', 'false')
  })
})

describe('escalation', () => {
  it('UI-T18: shows the banner for NeedsHumanInvestigation, which has no escalation event', async () => {
    const { send } = await renderLive()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    await send(bySequence(1), stateChanged(2, 'Diagnosing', 'NeedsHumanInvestigation', 'Top confidence 0.48'))

    const banner = screen.getByRole('alert')
    expect(banner).toHaveTextContent('Sentinel needs a human to investigate')
    expect(banner).toHaveTextContent('Top confidence 0.48')
    expect(banner).toHaveTextContent('Stopped during: Diagnosing')
    expect(screen.getByText('Needs human investigation', { selector: 'span' })).toBeInTheDocument()
  })

  it('shows one banner for an escalation, even when its event is duplicated', async () => {
    const { send } = await renderLive()
    await send(bySequence(1), stateChanged(2, 'ValidationFailed', 'Escalated', 'Retries exhausted'))
    await send(escalated(3), escalated(3))

    expect(screen.getAllByRole('alert')).toHaveLength(1)
    expect(screen.getByRole('alert')).toHaveTextContent('Retries exhausted')
    expect(screen.getByRole('alert')).toHaveTextContent('Stopped during: Validation failed')
    expect(screen.getByText('Escalated', { selector: 'span' })).toBeInTheDocument()
    expect(timelineItems()).toHaveLength(3)
  })

  it('shows the banner for the fixture failure replay', async () => {
    const stream = createIncidentStream('fake', { scenario: 'failure' })
    render(page(() => stream))
    expect(await screen.findByRole('alert', undefined, { timeout: 3000 })).toHaveTextContent(
      'Rollback verification failed',
    )
  })

  it('shows the banner from the incident status alone, without inventing a reason', async () => {
    server.use(
      http.get(api('/incidents/:id'), () => HttpResponse.json({ ...incidentDetail, state: 'Escalated' })),
    )
    await renderLive()
    expect(screen.getByRole('alert')).toHaveTextContent(/^Escalated: Sentinel has handed this incident to a human$/)
  })

  it('links a failed deployment to its run, and drops the banner when a re-run carries on', async () => {
    const { send } = await renderLive()
    const run = 'https://github.com/acme/payments/actions/runs/99'
    await send(escalated(1, `The staging deployment failed in GitHub (payments-cd, ${run}). Re-run it to carry on, or close the incident.`))
    expect(within(screen.getByRole('alert')).getByRole('link', { name: run })).toHaveAttribute('href', run)
    await send(stateChanged(2, 'Escalated', 'DeployingStaging'))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('PL-24: links a run on the company\'s own server, but never an http address', async () => {
    const { send } = await renderLive()
    const run = 'https://git.acme.example/payments/actions/runs/7'
    await send(escalated(1, `Failed, see ${run}. Mirror: http://git.acme.example/7`))
    const links = within(screen.getByRole('alert')).getAllByRole('link')
    expect(links.map((link) => link.getAttribute('href'))).toEqual([run])
    expect(links[0]).toHaveAttribute('rel', 'noopener noreferrer')
  })

  it('removes the banner once the incident is closed', async () => {
    const { send } = await renderLive()
    await send(escalated(1))
    expect(screen.getByRole('alert')).toBeInTheDocument()
    await send(stateChanged(2, 'Escalated', 'Closed'))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })
})

describe('loading, empty and error states', () => {
  it('shows a loading state', () => {
    render(page(() => controllableStream().stream))
    expect(screen.getByText('Loading incident…')).toBeInTheDocument()
  })

  it('shows empty states', async () => {
    const empty = () => HttpResponse.json([])
    server.use(http.get(api('/incidents/:id/evidence'), empty), http.get(api('/incidents/:id/findings'), empty))
    render(page(() => controllableStream().stream))
    expect(await screen.findByText('No evidence collected yet.')).toBeInTheDocument()
    expect(await screen.findByText('No hypotheses yet.')).toBeInTheDocument()
    expect(screen.getByText('No events yet.')).toBeInTheDocument()
  })

  it('says when the incident does not exist', async () => {
    render(page(() => controllableStream().stream, '/incidents/INC-9999'))
    expect(await screen.findByRole('heading', { name: 'Incident not found' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Back to overview' })).toHaveAttribute('href', '/overview')
  })

  it('keeps the findings when evidence fails, and recovers on retry', async () => {
    server.use(http.get(api('/incidents/:id/evidence'), () => new HttpResponse(null, { status: 503 }), { once: true }))
    render(page(() => controllableStream().stream))
    expect(await screen.findByText('Could not load evidence.')).toBeInTheDocument()
    await screen.findByRole('list', { name: 'Ranked hypotheses' })
    expect(screen.getAllByRole('button', { name: 'Evidence not loaded' })[0]).toBeDisabled()

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }))
    expect(await screen.findByRole('list', { name: 'Metrics (4)' })).toBeInTheDocument()
    await waitFor(() => expect(screen.queryByText('Could not load evidence.')).not.toBeInTheDocument())
  })
})
