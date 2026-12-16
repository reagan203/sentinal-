import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { delay, http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes } from 'react-router'
import type { EnvironmentStatus, PipelineRun, Remediation, Rollback, User, Verification } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import {
  approver,
  buildTimeline,
  environments,
  IDS,
  incidentSummary,
  loginResponseFor,
  remediation,
  remediationPipeline,
  verificationFor,
  viewer,
} from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import type { CreateStream } from '@/realtime/app-incident-stream'
import { parseIncidentEvent, type IncidentEventEnvelope } from '@/realtime/events.schema'
import { controllableStream } from '@/test/controllable-stream'
import DeploymentsPage from './DeploymentsPage'

const api = (path: string) => `*/api/v1${path}`
const recorded = buildTimeline().map(parseIncidentEvent)
const pipelineEvents = recorded.filter((e) => e.type === 'PipelineStageChanged')
const RUN_URL = 'https://github.com/example-org/sentinel-demo/actions/runs/1188234'
const ROLLBACK_ID = '0000b000-0000-4000-8000-000000000001'

function problem(status: number, title: string, detail: string, extra: Record<string, unknown> = {}) {
  return HttpResponse.json(
    { type: 'about:blank', title, status, detail, ...extra },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  )
}

function seedSession(user: User) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
}

function renderPage(path = '/deployments', createStream: CreateStream = () => controllableStream().stream) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path="/deployments" element={<DeploymentsPage createStream={createStream} />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

async function renderLive() {
  const control = controllableStream()
  renderPage('/deployments', () => control.stream)
  await screen.findByText('Live updates on')
  const send = async (...events: IncidentEventEnvelope[]) => {
    for (const event of events) await control.emit('any', event)
  }
  return { send }
}

function pipelineRuns(runs: PipelineRun[]) {
  server.use(http.get(api('/remediations/:id/pipeline'), () => HttpResponse.json({ ...remediationPipeline, runs })))
}

const productionRun = (overrides: Partial<PipelineRun> = {}): PipelineRun => ({
  id: '00000601-0000-4000-8000-000000000601',
  externalRunId: 1188234,
  workflow: 'cd.yml',
  job: 'production',
  status: 'Queued',
  conclusion: 'ActionRequired',
  url: RUN_URL,
  startedAt: null,
  completedAt: null,
  ...overrides,
})

const stageList = () => screen.findByRole('list', { name: 'Pipeline stages' })
const stageTexts = () =>
  within(screen.getByRole('list', { name: 'Pipeline stages' }))
    .getAllByRole('listitem')
    .map((item) => item.textContent)

const rollbackProposal: Remediation = {
  ...remediation,
  id: ROLLBACK_ID,
  kind: 'Rollback',
  status: 'Proposed',
  branchName: null,
  explanation: 'Production error rate rose after the last deploy.',
  risks: 'Returns production to the last verified version.',
  filesChanged: [],
  linesChanged: 0,
}

function incidentRemediations(list: Remediation[]) {
  server.use(http.get(api('/incidents/:id/remediations'), () => HttpResponse.json(list)))
}

/** Counts rollback approvals; answers 202 after a short delay unless told otherwise. */
function countRollbackApprovals(respond?: () => Response | Promise<Response>) {
  const calls: string[] = []
  server.use(
    http.post(api('/rollbacks/:id/approve'), async ({ params }) => {
      calls.push(String(params.id))
      if (respond) return respond()
      await delay(50)
      const body: Rollback = {
        id: ROLLBACK_ID,
        serviceId: IDS.service,
        incidentId: IDS.incident,
        environment: 'production',
        targetVersion: '1.4.1',
        targetImageTag: 'ghcr.io/example/payments-api:1.4.1-3f8a2b7',
        status: 'Approved',
        reason: 'Error rate rose after deploy.',
        createdAt: '2026-11-28T14:55:00Z',
      }
      return HttpResponse.json(body, { status: 202 })
    }),
  )
  return calls
}

const rollButton = () => screen.findByRole('button', { name: 'Roll back' })
const dialog = () => screen.getByRole('dialog', { name: 'Approve this rollback' })
const confirmButton = () => within(dialog()).getByRole('button', { name: /^(Approve rollback|Approving…)$/ })

async function openRollbackDialog() {
  incidentRemediations([remediation, rollbackProposal])
  renderPage()
  fireEvent.click(await rollButton())
  return dialog()
}

beforeEach(() => {
  vi.stubEnv('VITE_ENABLE_MSW', '')
  sessionStorage.clear()
  seedSession(approver)
})

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('environments and history', () => {
  it('shows loading, then staging and production status for the service', async () => {
    renderPage()
    expect(screen.getByText('Loading environments…')).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 1, name: 'Deployments' })).toBeInTheDocument()
    const list = await screen.findByRole('list', { name: 'Environments' })
    const cards = within(list).getAllByRole('listitem')
    expect(cards.map((c) => within(c).getByRole('heading', { level: 3 }).textContent)).toEqual(['staging', 'production'])
    expect(within(cards[1]).getByText('1.4.3')).toBeInTheDocument()
    expect(within(cards[1]).getByText('Health:', { exact: false }).parentElement).toHaveTextContent('Health: Healthy')
    expect(within(cards[1]).getByText('Deploys need a reviewer in GitHub.')).toBeInTheDocument()
  })

  it('lists the deployment history newest first', async () => {
    renderPage()
    const table = await screen.findByRole('table', { name: 'Deployments of payments-api, newest first' })
    const versions = within(table).getAllByRole('rowheader').map((cell) => cell.textContent)
    expect(versions).toEqual(['1.4.2', '1.4.1'])
  })

  it('shows an empty history', async () => {
    server.use(http.get(api('/services/:id/deployments'), () => HttpResponse.json([])))
    renderPage()
    expect(await screen.findByText('No deployments recorded for payments-api.')).toBeInTheDocument()
    expect(screen.getAllByText(/^No deployment recorded in/)).toHaveLength(2)
  })

  it('shows an empty state when no service has environments', async () => {
    server.use(http.get(api('/environments'), () => HttpResponse.json([])))
    renderPage()
    expect(await screen.findByRole('heading', { name: 'No services yet' })).toBeInTheDocument()
  })

  it('shows an error with a working retry', async () => {
    let calls = 0
    server.use(
      http.get(api('/environments'), () => {
        calls++
        return calls === 1 ? problem(500, 'Server error', 'boom') : HttpResponse.json(environments)
      }),
    )
    renderPage()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Could not load environments.')
    fireEvent.click(within(alert).getByRole('button', { name: 'Retry' }))
    expect(await screen.findByRole('list', { name: 'Environments' })).toBeInTheDocument()
  })

  it('selects the service from ?service= and says when it does not exist', async () => {
    renderPage(`/deployments?service=${IDS.service}`)
    expect(await screen.findByRole('list', { name: 'Environments' })).toBeInTheDocument()

    renderPage('/deployments?service=00000000-0000-4000-8000-000000000000')
    expect(await screen.findByRole('heading', { name: 'Service not found' })).toBeInTheDocument()
  })

  it('offers a service picker only when there is more than one service', async () => {
    const other: EnvironmentStatus = {
      ...environments[0],
      id: '5e6d0a2b-0000-4000-8000-000000000301',
      serviceId: '5e6d0a2b-0000-4000-8000-000000000102',
      serviceName: 'orders-api',
    }
    server.use(http.get(api('/environments'), () => HttpResponse.json([...environments, other])))
    renderPage()
    const picker = await screen.findByRole('combobox', { name: 'Service' })
    expect(within(picker).getAllByRole('option').map((o) => o.textContent)).toEqual(['payments-api', 'orders-api'])
  })
})

describe('pipeline (UI-T27)', () => {
  it('UI-T27: shows the REST stages', async () => {
    renderPage()
    await stageList()
    expect(stageTexts()).toEqual(['ci.yml · buildStatus: Succeeded', 'cd.yml · deploy-stagingStatus: Succeeded'])
  })

  it('UI-T27: stages update from PipelineStageChanged events', async () => {
    pipelineRuns([])
    const { send } = await renderLive()
    expect(await screen.findByText('No pipeline stages reported yet.')).toBeInTheDocument()

    await send(pipelineEvents[0])
    await waitFor(() => expect(stageTexts()).toEqual(['ci.yml · buildStatus: Queued']))
    await send(pipelineEvents[1])
    await waitFor(() => expect(stageTexts()).toEqual(['ci.yml · buildStatus: In progress']))
    await send(pipelineEvents[2], pipelineEvents[3])
    await waitFor(() =>
      expect(stageTexts()).toEqual(['ci.yml · buildStatus: Succeeded', 'ci.yml · unitStatus: In progress']),
    )
  })

  it('UI-T27: applies out-of-order and duplicated events by sequence', async () => {
    pipelineRuns([])
    const { send } = await renderLive()
    await screen.findByText('No pipeline stages reported yet.')
    const [queued, inProgress, completed] = pipelineEvents

    await send(completed, queued, inProgress, completed, queued)
    await waitFor(() => expect(stageTexts()).toEqual(['ci.yml · buildStatus: Succeeded']))
  })

  it('UI-T27: an event older than the REST snapshot does not move a stage back', async () => {
    const { send } = await renderLive()
    await stageList()
    await send(pipelineEvents[0])
    expect(stageTexts()[0]).toBe('ci.yml · buildStatus: Succeeded')
  })

  it('UI-T27: an event refetches the pipeline from REST', async () => {
    let reads = 0
    server.use(
      http.get(api('/remediations/:id/pipeline'), () => {
        reads++
        return HttpResponse.json(remediationPipeline)
      }),
    )
    const { send } = await renderLive()
    await stageList()
    const before = reads
    await send(pipelineEvents[0])
    await waitFor(() => expect(reads).toBeGreaterThan(before))
  })

  it('says when no fix has been proposed', async () => {
    incidentRemediations([])
    renderPage()
    expect(await screen.findByText('No fix has been proposed for INC-1042 yet.')).toBeInTheDocument()
  })

  it('shows a pipeline error with a retry', async () => {
    let calls = 0
    server.use(
      http.get(api('/remediations/:id/pipeline'), () => {
        calls++
        return calls === 1 ? problem(500, 'Server error', 'boom') : HttpResponse.json(remediationPipeline)
      }),
    )
    renderPage()
    const alert = await screen.findByText('Could not load pipeline.')
    fireEvent.click(within(alert.parentElement!).getByRole('button', { name: 'Retry' }))
    expect(await stageList()).toBeInTheDocument()
  })
})

describe('waiting for approval (UI-T28)', () => {
  it('UI-T28: links to GitHub when the API gives an https: URL', async () => {
    pipelineRuns([productionRun()])
    renderPage()
    await stageList()
    const [stage] = within(screen.getByRole('list', { name: 'Pipeline stages' })).getAllByRole('listitem')
    expect(stage).toHaveTextContent('Waiting for approval in GitHub.')
    const link = within(stage).getByRole("link", { name: /^Review the deployment in GitHub\s*\(opens in a new tab\)$/ })
    expect(link).toHaveAttribute('href', RUN_URL)
    expect(link).toHaveAttribute('target', '_blank')
    expect(link).toHaveAttribute('rel', 'noopener noreferrer')
  })

  it('UI-T28: the waiting row is not tinted under its tinted badge (axe color-contrast regression)', async () => {
    pipelineRuns([productionRun()])
    renderPage()
    await stageList()
    const [stage] = within(screen.getByRole('list', { name: 'Pipeline stages' })).getAllByRole('listitem')
    expect(stage.className).not.toMatch(/\bbg-status-/)
  })

  it.each([
    ['missing', ''],
    ['not https:', 'http://github.com/example-org/sentinel-demo/actions/runs/1188234'],
    ['a script URL', 'javascript:alert(1)'],
  ])('UI-T28: shows the text without a link when the URL is %s', async (_case, url) => {
    pipelineRuns([productionRun({ url })])
    renderPage()
    await stageList()
    const [stage] = within(screen.getByRole('list', { name: 'Pipeline stages' })).getAllByRole('listitem')
    expect(stage).toHaveTextContent('Waiting for approval in GitHub.')
    expect(within(stage).queryByRole('link')).not.toBeInTheDocument()
    expect(stage).toHaveTextContent('GitHub did not provide a link.')
  })

  it('UI-T28: the waiting text appears from the fixture event and goes when the job starts', async () => {
    pipelineRuns([])
    const { send } = await renderLive()
    const waiting = pipelineEvents.find((e) => e.type === 'PipelineStageChanged' && e.payload.conclusion === 'ActionRequired')!
    const started = pipelineEvents[pipelineEvents.indexOf(waiting) + 1]
    await send(waiting)
    expect(await screen.findByText('Waiting for approval in GitHub.', { exact: false })).toBeInTheDocument()
    await send(started)
    await waitFor(() => expect(screen.queryByText('Waiting for approval in GitHub.', { exact: false })).not.toBeInTheDocument())
  })
})

describe('before/after metrics (UI-T29)', () => {
  const passed = verificationFor('d3a10000-0000-4000-8000-000000000041')!

  function verification(overrides: Partial<Verification>) {
    server.use(
      http.get(api('/deployments/:id/verification'), ({ params }) =>
        HttpResponse.json({ ...passed, deploymentId: String(params.id), ...overrides }),
      ),
    )
  }

  it('UI-T29: shows both windows with labels and units, and the verdict badge', async () => {
    verification({})
    renderPage()
    const table = await screen.findByRole('table', { name: 'Before and after deploying version 1.4.2' })
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows.map((row) => within(row).getAllByRole('cell').map((c) => c.textContent))).toEqual([
      ['42.8', '0.4'],
      ['3120', '180'],
      ['100.0', '22.0'],
      ['1,200', '1,200'],
    ])
    expect(within(table).getAllByRole('rowheader').map((h) => h.textContent)).toEqual([
      'Error rate (%)',
      'p95 latency (ms)',
      'Connection pool in use (%)',
      'Requests (count)',
    ])
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Metric', 'Before', 'After'])
    const section = screen.getByRole('heading', { name: 'Recovery check' }).closest('[data-slot="card"]') ?? document.body
    expect(within(section as HTMLElement).getByText('Passed')).toHaveTextContent('Passed')
    expect(screen.getByText('error rate -42.4 pts')).toBeInTheDocument()
  })

  it('UI-T29: the verdict comes only from the API result', async () => {
    // The numbers improved, but the API says Failed: the badge says Failed.
    verification({ result: 'Failed', reason: 'pool usage above baseline' })
    renderPage()
    await screen.findByRole('table', { name: 'Before and after deploying version 1.4.2' })
    const verdicts = screen.getAllByText('Verdict:', { exact: false }).map((el) => el.parentElement?.textContent)
    expect(verdicts).toContain('Verdict: Failed')
    expect(verdicts).not.toContain('Verdict: Passed')
  })

  it.each(['Pending', 'Inconclusive'] as const)('UI-T29: shows a %s verdict', async (result) => {
    verification({ result })
    renderPage()
    await screen.findByRole('table', { name: 'Before and after deploying version 1.4.2' })
    expect(screen.getAllByText('Verdict:', { exact: false })[0].parentElement).toHaveTextContent(`Verdict: ${result}`)
  })

  it('UI-T29: says when a value is not reported', async () => {
    verification({ baseline: { errorRate: 0.1, p95Ms: 200, poolPct: 50 }, post: { errorRate: 0.01, p95Ms: 150, poolPct: 20 } })
    renderPage()
    const table = await screen.findByRole('table', { name: 'Before and after deploying version 1.4.2' })
    expect(within(table).queryByRole('rowheader', { name: 'Requests (count)' })).not.toBeInTheDocument()
  })

  it('shows a verification error with a retry', async () => {
    let calls = 0
    server.use(
      http.get(api('/deployments/:id/verification'), () => {
        calls++
        return calls === 1 ? problem(500, 'Server error', 'boom') : HttpResponse.json(passed)
      }),
    )
    renderPage()
    const alert = await screen.findByText('Could not load the production verification.')
    fireEvent.click(within(alert.parentElement!).getByRole('button', { name: 'Retry' }))
    expect(await screen.findByRole('table', { name: /^Before and after/ })).toBeInTheDocument()
  })
})

describe('rollback (UI-T30)', () => {
  it('UI-T30: hidden when no rollback is proposed, even for an Approver', async () => {
    renderPage()
    await screen.findByRole('list', { name: 'Environments' })
    await screen.findByRole('table', { name: /^Deployments of/ })
    expect(screen.queryByRole('heading', { name: 'Rollback' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Roll back' })).not.toBeInTheDocument()
  })

  it('UI-T30: hidden when the rollback is no longer proposed', async () => {
    incidentRemediations([remediation, { ...rollbackProposal, status: 'Approved' }])
    renderPage()
    expect(await screen.findByText('Rollback approved. Sentinel dispatches the rollback workflow.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Roll back' })).not.toBeInTheDocument()
  })

  it.each([
    ['Dispatched', 'Running', 'The rollback workflow is running.'],
    ['Completed', 'Completed', 'The rollback has been deployed.'],
    ['Rejected', 'Rejected', 'An Approver turned this rollback down, so nothing was rolled back.'],
    ['Failed', 'Not carried out', 'The rollback was replaced, so nothing was rolled back.'],
  ] as const)('shows where a %s rollback goes and how far it got', async (status, label, text) => {
    const rollback = { environment: 'staging', targetVersion: '1.4.1', targetImageTag: '1.4.1-3f8a2b7', status }
    incidentRemediations([remediation, { ...rollbackProposal, status: 'Approved', rollback }])
    renderPage()
    expect(await screen.findByText(text)).toBeInTheDocument()
    expect(screen.getByText(label)).toBeInTheDocument()
    expect(screen.getByText(/^staging to version/)).toHaveTextContent('staging to version 1.4.1')
    expect(screen.queryByRole('button', { name: 'Roll back' })).not.toBeInTheDocument()
  })

  it('names the version and environment before an Approver approves', async () => {
    const rollback = { environment: 'production', targetVersion: '1.4.1', targetImageTag: '1.4.1-3f8a2b7', status: 'Proposed' } as const
    incidentRemediations([remediation, { ...rollbackProposal, rollback }])
    renderPage()
    expect(await screen.findByText(/^Sentinel proposed a rollback/)).toHaveTextContent('return production to version 1.4.1')
  })

  it('asks the API for this service only', async () => {
    const asked: (string | null)[] = []
    server.use(
      http.get(api('/incidents'), ({ request }) => {
        asked.push(new URL(request.url).searchParams.get('serviceId'))
        return HttpResponse.json({ items: [], page: 1, pageSize: 1, total: 0 })
      }),
    )
    renderPage()
    expect(await screen.findByText('No incident for this service, so no fix pipeline has run.')).toBeInTheDocument()
    expect(asked[0]).toBe(IDS.service)
  })

  it('UI-T30: hidden for a Viewer, who sees why', async () => {
    seedSession(viewer)
    incidentRemediations([remediation, rollbackProposal])
    renderPage()
    expect(await screen.findByText('Read-only access. Deciding on a rollback needs the Approver role.')).toBeInTheDocument()
    expect(screen.getByText(rollbackProposal.explanation)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Roll back' })).not.toBeInTheDocument()
  })

  it('UI-T30: an Approver approves it and the page refreshes', async () => {
    const calls = countRollbackApprovals()
    let reads = 0
    server.use(
      http.get(api('/incidents/:id/remediations'), () => {
        reads++
        return HttpResponse.json([remediation, rollbackProposal])
      }),
    )
    renderPage()
    fireEvent.click(await rollButton())
    expect(dialog()).toHaveTextContent('Sentinel records your approval and dispatches the rollback workflow.')
    const readsBefore = reads
    fireEvent.click(confirmButton())
    expect(await screen.findByText('Rollback approved. Sentinel is dispatching the rollback workflow.')).toBeInTheDocument()
    expect(calls).toEqual([ROLLBACK_ID])
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    await waitFor(() => expect(reads).toBeGreaterThan(readsBefore))
  })

  it('UI-T30: a double submit sends exactly one request', async () => {
    const calls = countRollbackApprovals()
    await openRollbackDialog()
    const confirm = confirmButton()
    fireEvent.click(confirm)
    fireEvent.click(confirm)
    fireEvent.click(confirm)
    await screen.findByText('Rollback approved. Sentinel is dispatching the rollback workflow.')
    expect(calls).toHaveLength(1)
  })

  it('cannot be closed while the approval is being sent', async () => {
    countRollbackApprovals(async () => {
      await delay(200)
      return HttpResponse.json({}, { status: 202 })
    })
    await openRollbackDialog()
    fireEvent.click(confirmButton())
    await waitFor(() => expect(confirmButton()).toHaveTextContent('Approving…'))
    fireEvent.keyDown(dialog(), { key: 'Escape' })
    expect(dialog()).toBeInTheDocument()
    expect(within(dialog()).getByRole('button', { name: 'Cancel' })).toBeDisabled()
  })

  it('explains a 409 in the dialog', async () => {
    countRollbackApprovals(() =>
      problem(409, 'Conflict', 'The rollback was already approved.', { type: 'https://sentinel.dev/problems/invalid-state' }),
    )
    await openRollbackDialog()
    fireEvent.click(confirmButton())
    expect(await within(dialog()).findByRole('alert')).toHaveTextContent(
      'This rollback can no longer be approved: The rollback was already approved. The page has been refreshed.',
    )
    expect(confirmButton()).toBeEnabled()
  })

  it('explains a 403 in the dialog', async () => {
    countRollbackApprovals(() => problem(403, 'Forbidden', 'Approver role required.'))
    await openRollbackDialog()
    fireEvent.click(confirmButton())
    expect(await within(dialog()).findByRole('alert')).toHaveTextContent('Only an Approver can approve a rollback.')
  })

  it('an Approver rejects it with a reason', async () => {
    const reasons: unknown[] = []
    incidentRemediations([remediation, rollbackProposal])
    server.use(
      http.post(api('/rollbacks/:id/reject'), async ({ params, request }) => {
        reasons.push(params.id, await request.json())
        return HttpResponse.json({
          id: ROLLBACK_ID,
          serviceId: IDS.service,
          incidentId: IDS.incident,
          environment: 'production',
          targetVersion: '1.4.1',
          targetImageTag: '1.4.1-3f8a2b7',
          status: 'Rejected',
          reason: rollbackProposal.explanation,
          createdAt: rollbackProposal.createdAt,
        } satisfies Rollback)
      }),
    )
    renderPage()
    fireEvent.click(await screen.findByRole('button', { name: 'Reject rollback' }))
    const form = within(screen.getByRole('dialog', { name: 'Reject this rollback' }))
    fireEvent.click(form.getByRole('button', { name: 'Reject rollback' }))
    expect(form.getByText('Enter a reason for rejecting this rollback.')).toBeInTheDocument()
    fireEvent.change(form.getByRole('textbox'), { target: { value: '  The errors stopped on their own.  ' } })
    fireEvent.click(form.getByRole('button', { name: 'Reject rollback' }))
    expect(await screen.findByText('Rollback rejected. Nothing was rolled back.')).toBeInTheDocument()
    expect(reasons).toEqual([ROLLBACK_ID, { reason: 'The errors stopped on their own.' }])
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('ends the session on a 401', async () => {
    countRollbackApprovals(() => problem(401, 'Unauthorized', 'Token expired.'))
    await openRollbackDialog()
    fireEvent.click(confirmButton())
    await waitFor(() => expect(sessionStore.getSession()).toBeNull())
  })
})

describe('proposing a rollback by hand', () => {
  const openProposal = async () => {
    renderPage()
    fireEvent.click(await screen.findByRole('button', { name: 'Propose a rollback' }))
    return within(screen.getByRole('dialog', { name: 'Propose a rollback' }))
  }
  const send = (form: ReturnType<typeof within>) => fireEvent.click(form.getByRole('button', { name: 'Propose rollback' }))

  it('starts on production and shows the proposal for approval', async () => {
    const form = await openProposal()
    expect(form.getByLabelText('Environment')).toHaveValue('production')
    expect(within(form.getByLabelText('Return to')).getAllByRole('option').map((o) => o.textContent)).toEqual([
      'Latest verified version',
      '1.4.2',
      '1.4.1',
    ])
    fireEvent.change(form.getByLabelText('Reason'), { target: { value: 'Errors rose after the last release.' } })
    send(form)
    expect(await screen.findByText(/^Sentinel proposed a rollback/)).toHaveTextContent('return production to version 1.4.1')
    expect(screen.getByText('Errors rose after the last release.')).toBeInTheDocument()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Propose a rollback' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Roll back' })).toBeInTheDocument()
  })

  it('asks for a reason, and shows why the API refused a version', async () => {
    const form = await openProposal()
    send(form)
    expect(form.getByText('Say why it should be rolled back.')).toBeInTheDocument()
    fireEvent.change(form.getByLabelText('Reason'), { target: { value: 'Errors rose.' } })
    fireEvent.change(form.getByLabelText('Return to'), { target: { value: '1.4.2' } })
    send(form)
    expect(await form.findByRole('alert')).toHaveTextContent('Version 1.4.2 has no Passed verification in production')
  })

  it('finds a rollback on an older incident that is still open', async () => {
    const newest = { ...incidentSummary, id: '7b1e3c0a-4d2f-4a8e-9b61-2f0c8d1e2001', key: 'INC-2001' }
    const older = { ...incidentSummary, state: 'Escalated' as const, resolvedAt: null }
    server.use(
      http.get(api('/incidents'), () => HttpResponse.json({ items: [newest, older], page: 1, pageSize: 20, total: 2 })),
      http.get(api('/incidents/:id/remediations'), ({ params }) =>
        HttpResponse.json(params.id === older.id ? [rollbackProposal] : []),
      ),
    )
    renderPage()
    expect(await screen.findByRole('button', { name: 'Roll back' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'INC-2001' })).toBeInTheDocument()
  })

  it('is not offered to a Viewer', async () => {
    seedSession(viewer)
    renderPage()
    await screen.findByRole('table')
    expect(screen.queryByRole('button', { name: 'Propose a rollback' })).not.toBeInTheDocument()
  })
})

describe('simulated labelling', () => {
  it('labels the screen Simulated when mock data is on', async () => {
    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    renderPage()
    expect(await screen.findByText('Simulated')).toBeInTheDocument()
  })

  it('has no Simulated label against a real API', async () => {
    renderPage()
    await screen.findByRole('list', { name: 'Environments' })
    expect(screen.queryByText('Simulated')).not.toBeInTheDocument()
  })
})
