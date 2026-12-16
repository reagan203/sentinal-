import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { delay, http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes } from 'react-router'
import type { Approval, IncidentState, User, ValidationRun } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import {
  approver,
  incidentDetail,
  loginResponseFor,
  remediation,
  REMEDIATION_ID,
  validationRuns,
  viewer,
} from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import RemediationPage from './RemediationPage'

const api = (path: string) => `*/api/v1${path}`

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

function renderPage(id = REMEDIATION_ID) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <MemoryRouter initialEntries={[`/remediations/${id}`]}>
          <Routes>
            <Route path="/remediations/:remediationId" element={<RemediationPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

/** The fixture incident is finished; most decision tests need it waiting for approval. */
function incidentIn(state: IncidentState) {
  server.use(http.get(api('/incidents/:id'), () => HttpResponse.json({ ...incidentDetail, state })))
}

function validationOutcome(outcome: ValidationRun['outcome'], failed = 0) {
  server.use(
    http.get(api('/remediations/:id/validation'), () =>
      HttpResponse.json(validationRuns.map((run) => ({ ...run, outcome, failed }))),
    ),
  )
}

/** Counts approve requests and answers like the server: 200 the first time, 409 after. */
function countApprovals(respond?: () => Response | Promise<Response>) {
  const calls: unknown[] = []
  server.use(
    http.post(api('/remediations/:id/approve'), async ({ request }) => {
      calls.push(await request.json().catch(() => undefined))
      if (respond) return respond()
      await delay(50)
      const approval: Approval = {
        id: '0000a000-0000-4000-8000-000000000001',
        remediationId: REMEDIATION_ID,
        userId: approver.id,
        decision: 'Approved',
        reason: null,
        createdAt: '2026-11-28T14:37:00Z',
      }
      return HttpResponse.json(approval)
    }),
  )
  return calls
}

const approveButton = () => screen.getByRole('button', { name: /^(Approve|Approving…)$/ })
const rejectButton = () => screen.getByRole('button', { name: 'Reject' })
const decisionLoaded = () => screen.findByRole('group', { name: 'Decision' })

async function readyToDecide() {
  incidentIn('AwaitingApproval')
  renderPage()
  await decisionLoaded()
  await waitFor(() => expect(approveButton()).toBeEnabled())
}

beforeEach(() => {
  vi.stubEnv('VITE_ENABLE_MSW', '')
  sessionStorage.clear()
  seedSession(approver)
})

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('proposed fix', () => {
  it('shows a loading state, then the explanation, risks and changed files', async () => {
    renderPage()
    expect(screen.getByText('Loading remediation…')).toBeInTheDocument()
    expect(await screen.findByRole('heading', { level: 2, name: 'Proposed fix' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 1, name: 'Remediation' })).toBeInTheDocument()
    expect(screen.getByText(remediation.risks)).toBeInTheDocument()
    expect(screen.getByText(remediation.branchName!)).toBeInTheDocument()
    const files = screen.getByRole('list', { name: 'Files changed' })
    for (const path of remediation.filesChanged) expect(within(files).getByText(path)).toBeInTheDocument()
    expect(await screen.findByRole('link', { name: /INC-1042: payments-api error rate/ })).toHaveAttribute(
      'href',
      `/incidents/${incidentDetail.id}`,
    )
  })

  it('says when the remediation does not exist', async () => {
    renderPage('00000000-0000-4000-8000-00000000dead')
    expect(await screen.findByRole('heading', { level: 2, name: 'Remediation not found' })).toBeInTheDocument()
    expect(screen.queryByRole('group', { name: 'Decision' })).not.toBeInTheDocument()
  })

  it('offers a retry when the remediation fails to load, and recovers', async () => {
    let fail = true
    server.use(
      http.get(api('/remediations/:id'), () => (fail ? problem(500, 'Server error', 'boom') : HttpResponse.json(remediation))),
    )
    renderPage()
    const alert = await screen.findByText('Could not load remediation.')
    fail = false
    fireEvent.click(within(alert.closest('[role="alert"]') as HTMLElement).getByRole('button', { name: 'Retry' }))
    expect(await screen.findByRole('heading', { level: 2, name: 'Proposed fix' })).toBeInTheDocument()
  })

  it('labels the screen as simulated only when mocks are on', async () => {
    const { unmount } = renderPage()
    await decisionLoaded()
    expect(screen.queryByText('Simulated')).not.toBeInTheDocument()
    unmount()

    vi.stubEnv('VITE_ENABLE_MSW', 'true')
    renderPage()
    expect(screen.getByText('Simulated')).toBeInTheDocument()
  })
})

describe('diff', () => {
  it('UI-T22: renders file headers, added and removed lines', async () => {
    renderPage()
    const file = await screen.findByRole('region', { name: 'demo/PaymentsApi/src/Services/PaymentProcessor.cs' })
    expect(within(file).getByText('1 addition, 3 deletions')).toBeInTheDocument()
    const lines = within(file).getByRole('list', { name: /^Changes in/ })
    const text = (kind: string) =>
      Array.from(lines.querySelectorAll(`[data-kind="${kind}"]`)).map((line) => line.textContent)
    expect(text('hunk')).toEqual(['@@ -9,9 +9,7 @@'])
    expect(text('add')).toEqual([expect.stringContaining('Added:         await using var conn')])
    expect(text('remove')).toHaveLength(3)
    expect(text('remove')[0]).toContain('Removed:         var conn = await _dataSource.OpenConnectionAsync(ct);')
  })

  it('renders diff content as text, never as HTML', async () => {
    server.use(
      http.get(api('/remediations/:id/diff'), () =>
        new HttpResponse(
          ['--- a/x.html', '+++ b/x.html', '@@ -1 +1 @@', '-<b>old</b>', '+<img src=x onerror="alert(1)"><script>alert(2)</script>'].join('\n'),
          { headers: { 'Content-Type': 'text/x-diff' } },
        ),
      ),
    )
    const { container } = renderPage()
    expect(await screen.findByText('<img src=x onerror="alert(1)"><script>alert(2)</script>')).toBeInTheDocument()
    expect(screen.getByText('<b>old</b>')).toBeInTheDocument()
    expect(container.querySelector('img, script, b')).toBeNull()
  })

  it('says when there are no changes', async () => {
    server.use(http.get(api('/remediations/:id/diff'), () => new HttpResponse('', { headers: { 'Content-Type': 'text/x-diff' } })))
    renderPage()
    expect(await screen.findByText('The fix has no code changes to show.')).toBeInTheDocument()
  })

  it('offers a retry when the diff fails to load', async () => {
    server.use(http.get(api('/remediations/:id/diff'), () => problem(503, 'Unavailable', 'try later')))
    renderPage()
    expect(await screen.findByText('Could not load diff.')).toBeInTheDocument()
  })
})

describe('sandbox validation', () => {
  it('UI-T23: shows the outcome with passed and failed counts', async () => {
    validationOutcome('Failed', 2)
    renderPage()
    const counts = await screen.findByLabelText('Test results')
    expect(within(counts).getByText('Passed').nextElementSibling).toHaveTextContent('48')
    expect(within(counts).getByText('Failed').nextElementSibling).toHaveTextContent('2')
    expect(screen.getByText('Failed', { selector: 'span' })).toBeInTheDocument()
    expect(screen.getByText('Sandbox log')).toBeInTheDocument()
  })

  it('names the failing tests once each', async () => {
    const failing = 'PaymentsApi.Tests.PoolTests.Create_ManyRequests_ReturnsConnections'
    server.use(
      http.get(api('/remediations/:id/validation'), () =>
        HttpResponse.json(
          validationRuns.map((run) => ({ ...run, outcome: 'Failed', failed: 1, report: { failedTests: [failing, failing] } })),
        ),
      ),
    )
    renderPage()
    const list = await screen.findByRole('list', { name: 'Failing tests' })
    expect(within(list).getAllByRole('listitem').map((item) => item.textContent)).toEqual([failing])
  })

  it('says when the fix has not been validated', async () => {
    server.use(http.get(api('/remediations/:id/validation'), () => HttpResponse.json([])))
    renderPage()
    expect(await screen.findByText('This fix has not been run in the sandbox yet.')).toBeInTheDocument()
  })
})

describe('decision gating', () => {
  it('UI-T24: Approve is enabled only when validation Passed and the incident awaits approval', async () => {
    incidentIn('AwaitingApproval')
    validationOutcome('Passed')
    const { unmount } = renderPage()
    await decisionLoaded()
    await waitFor(() => expect(approveButton()).toBeEnabled())
    unmount()

    for (const outcome of ['Failed', 'Inconclusive'] as const) {
      validationOutcome(outcome, outcome === 'Failed' ? 1 : 0)
      const view = renderPage()
      await screen.findByText(/only a passed fix can be approved/)
      expect(approveButton()).toBeDisabled()
      expect(approveButton()).toHaveAccessibleDescription(/only a passed fix can be approved/)
      // Rejecting a failed fix is still allowed (once the incident state has loaded).
      await waitFor(() => expect(rejectButton()).toBeEnabled())
      expect(approveButton()).toBeDisabled()
      view.unmount()
    }
  })

  it('UI-T24: Approve and Reject are disabled when the incident is not awaiting approval', async () => {
    renderPage() // the fixture incident is Resolved
    await screen.findByText(/not awaiting approval/)
    expect(approveButton()).toBeDisabled()
    expect(rejectButton()).toBeDisabled()
  })

  it('UI-T24: only the latest attempt can be decided', async () => {
    incidentIn('AwaitingApproval')
    server.use(
      http.get(api('/incidents/:id/remediations'), () =>
        HttpResponse.json([remediation, { ...remediation, id: '00000300-0000-4000-8000-000000000301', attempt: 2 }]),
      ),
    )
    renderPage()
    await screen.findByText(/A newer fix exists \(attempt 2\)/)
    expect(approveButton()).toBeDisabled()
  })

  it('shows the recorded decision instead of buttons once the fix is decided', async () => {
    server.use(http.get(api('/remediations/:id'), () => HttpResponse.json({ ...remediation, status: 'Approved' })))
    renderPage()
    expect(await screen.findByText('Decision recorded:')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument()
  })

  it('UI-T21: a Viewer sees no decision controls', async () => {
    seedSession(viewer)
    incidentIn('AwaitingApproval')
    renderPage()
    expect(await screen.findByText(/Read-only access/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /^(approve|reject)$/i })).not.toBeInTheDocument()
  })
})

describe('approve', () => {
  it('UI-T26: double-clicking Approve sends exactly one request', async () => {
    const calls = countApprovals()
    await readyToDecide()
    const button = approveButton()
    fireEvent.click(button)
    fireEvent.click(button)
    fireEvent.click(button)
    expect(await screen.findByText('Approval recorded.')).toBeInTheDocument()
    expect(calls).toHaveLength(1)
    expect(calls[0]).toEqual({})
  })

  it('sends the comment and an idempotency key', async () => {
    const calls = countApprovals()
    const keys: (string | null)[] = []
    server.events.on('request:start', ({ request }) => {
      if (request.url.endsWith('/approve')) keys.push(request.headers.get('Idempotency-Key'))
    })
    await readyToDecide()
    fireEvent.change(screen.getByLabelText('Comment (optional)'), { target: { value: ' Checked the diff. ' } })
    fireEvent.click(approveButton())
    await screen.findByText('Approval recorded.')
    server.events.removeAllListeners()
    expect(calls).toEqual([{ comment: 'Checked the diff.' }])
    expect(keys).toEqual([expect.stringMatching(/.{8,}/)])
  })

  it('disables both buttons while the request is in flight', async () => {
    countApprovals()
    await readyToDecide()
    fireEvent.click(approveButton())
    expect(await screen.findByRole('button', { name: 'Approving…' })).toBeDisabled()
    expect(rejectButton()).toBeDisabled()
    await screen.findByText('Approval recorded.')
  })

  it('refreshes the fix and its incident after approving', async () => {
    countApprovals()
    let remediationReads = 0
    server.use(
      http.get(api('/remediations/:id'), () => {
        remediationReads++
        return HttpResponse.json(remediationReads > 1 ? { ...remediation, status: 'Approved' } : remediation)
      }),
    )
    await readyToDecide()
    fireEvent.click(approveButton())
    expect(await screen.findByText('Decision recorded:')).toBeInTheDocument()
    expect(remediationReads).toBeGreaterThan(1)
  })

  it('keeps both buttons disabled and keeps reading until the worker has acted on the decision', async () => {
    const calls = countApprovals()
    let decided = false
    server.use(
      http.get(api('/remediations/:id'), () =>
        HttpResponse.json({ ...remediation, status: decided ? 'PullRequestOpened' : 'Validated' }),
      ),
    )
    await readyToDecide()
    fireEvent.click(approveButton())
    await screen.findByText('Approval recorded.')
    // The API has answered, but the fix still reads Validated and the incident AwaitingApproval.
    expect(approveButton()).toBeDisabled()
    expect(rejectButton()).toBeDisabled()
    fireEvent.click(approveButton())
    expect(calls).toHaveLength(1)

    decided = true
    expect(await screen.findByText('Approved, pull request opened', undefined, { timeout: 6_000 })).toBeInTheDocument()
  }, 15_000)

  it('explains a 409 and reloads the page data', async () => {
    countApprovals(() =>
      problem(409, 'Conflict', 'An approval already exists for this remediation.', {
        type: 'https://sentinel.dev/problems/invalid-state',
        currentState: 'PullRequestOpened',
      }),
    )
    await readyToDecide()
    let incidentReads = 0
    server.use(
      http.get(api('/incidents/:id'), () => {
        incidentReads++
        return HttpResponse.json({ ...incidentDetail, state: 'PullRequestOpened' })
      }),
    )
    fireEvent.click(approveButton())
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('This fix can no longer be approved: An approval already exists for this remediation.')
    expect(alert).toHaveTextContent('Incident state is now "Pull request opened".')
    await waitFor(() => expect(incidentReads).toBeGreaterThan(0))
    await waitFor(() => expect(approveButton()).toBeDisabled())
  })

  it('explains a 403', async () => {
    countApprovals(() => problem(403, 'Forbidden', 'Approver role required.'))
    await readyToDecide()
    fireEvent.click(approveButton())
    expect(await screen.findByRole('alert')).toHaveTextContent('Only an Approver can approve a fix.')
    // The button is usable again for a retry.
    expect(approveButton()).toBeEnabled()
  })

  it('ends the session on a 401', async () => {
    countApprovals(() => problem(401, 'Unauthorized', 'Token expired.'))
    await readyToDecide()
    fireEvent.click(approveButton())
    await waitFor(() => expect(sessionStore.getSession()).toBeNull())
  })

  it('can be approved from the keyboard', async () => {
    const calls = countApprovals()
    await readyToDecide()
    approveButton().focus()
    expect(approveButton()).toHaveFocus()
    // A native button activates on Enter and Space; the click is what the browser dispatches.
    fireEvent.keyDown(approveButton(), { key: 'Enter' })
    fireEvent.click(approveButton())
    await screen.findByText('Approval recorded.')
    expect(calls).toHaveLength(1)
  })
})

describe('reject', () => {
  function countRejections(respond?: () => Response) {
    const bodies: unknown[] = []
    server.use(
      http.post(api('/remediations/:id/reject'), async ({ request }) => {
        bodies.push(await request.json())
        if (respond) return respond()
        const approval: Approval = {
          id: '0000a000-0000-4000-8000-000000000002',
          remediationId: REMEDIATION_ID,
          userId: approver.id,
          decision: 'Rejected',
          reason: 'Diff touches the wrong file.',
          createdAt: '2026-11-28T14:37:00Z',
        }
        return HttpResponse.json(approval)
      }),
    )
    return bodies
  }

  const dialog = () => screen.getByRole('dialog', { name: 'Reject this fix' })
  const reasonField = () => within(dialog()).getByLabelText('Reason for rejecting')

  it('UI-T25: Reject needs a reason and shows an inline error without sending anything', async () => {
    const bodies = countRejections()
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: '   ' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Reject fix' }))

    expect(within(dialog()).getByRole('alert')).toHaveTextContent('Enter a reason for rejecting this fix.')
    expect(reasonField()).toHaveAttribute('aria-invalid', 'true')
    expect(reasonField()).toHaveAccessibleDescription('Enter a reason for rejecting this fix.')
    expect(reasonField()).toHaveFocus()
    expect(bodies).toHaveLength(0)
  })

  it('UI-T25: sends the trimmed reason and closes the dialog', async () => {
    const bodies = countRejections()
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: '  Diff touches the wrong file.  ' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Reject fix' }))

    expect(await screen.findByText('Rejection recorded.')).toBeInTheDocument()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(bodies).toEqual([{ reason: 'Diff touches the wrong file.' }])
  })

  it('shows the server field error for a reason it rejects (400)', async () => {
    countRejections(() =>
      problem(400, 'Validation failed', 'reason too short', { errors: { reason: ['Give a reason of at least 10 characters.'] } }),
    )
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: 'too short' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Reject fix' }))
    expect(await within(dialog()).findByRole('alert')).toHaveTextContent('Give a reason of at least 10 characters.')
    expect(reasonField()).toHaveAttribute('aria-invalid', 'true')
  })

  it('explains a 409 inside the dialog', async () => {
    countRejections(() => problem(409, 'Conflict', 'The incident is no longer awaiting approval.'))
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: 'Diff touches the wrong file.' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Reject fix' }))
    expect(await within(dialog()).findByRole('alert')).toHaveTextContent(
      'This fix can no longer be rejected: The incident is no longer awaiting approval.',
    )
  })

  it('a double submit sends one rejection', async () => {
    const bodies = countRejections()
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: 'Diff touches the wrong file.' } })
    const submit = within(dialog()).getByRole('button', { name: 'Reject fix' })
    fireEvent.click(submit)
    fireEvent.click(submit)
    await screen.findByText('Rejection recorded.')
    expect(bodies).toHaveLength(1)
  })

  it('is a labelled dialog that focuses the reason, closes on Escape and returns focus', async () => {
    await readyToDecide()
    rejectButton().focus()
    fireEvent.click(rejectButton())

    // Modal: Radix hides the rest of the page from assistive tech (aria-hidden) rather than setting aria-modal.
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument()
    expect(dialog()).toHaveAccessibleDescription(/records the reason/)
    expect(reasonField()).toHaveFocus()

    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    // Radix moves focus back on the next tick.
    await waitFor(() => expect(rejectButton()).toHaveFocus())
  })

  it('keeps Tab inside the dialog', async () => {
    await readyToDecide()
    fireEvent.click(rejectButton())
    // The trap wraps at the edges: the reason field is first, the Close (×) button last.
    const close = within(dialog()).getByRole('button', { name: 'Close' })
    close.focus()
    fireEvent.keyDown(close, { key: 'Tab' })
    expect(reasonField()).toHaveFocus()
    fireEvent.keyDown(reasonField(), { key: 'Tab', shiftKey: true })
    expect(close).toHaveFocus()
  })

  it('cannot be closed while the rejection is being sent', async () => {
    server.use(
      http.post(api('/remediations/:id/reject'), async () => {
        await delay(150)
        return HttpResponse.json({
          id: '0000a000-0000-4000-8000-000000000003',
          remediationId: REMEDIATION_ID,
          userId: approver.id,
          decision: 'Rejected',
          reason: 'Diff touches the wrong file.',
          createdAt: '2026-11-28T14:37:00Z',
        } satisfies Approval)
      }),
    )
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: 'Diff touches the wrong file.' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Reject fix' }))

    expect(await within(dialog()).findByRole('button', { name: 'Rejecting…' })).toBeDisabled()
    expect(within(dialog()).queryByRole('button', { name: 'Close' })).not.toBeInTheDocument()
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(dialog()).toBeInTheDocument()

    expect(await screen.findByText('Rejection recorded.')).toBeInTheDocument()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('Cancel closes without sending', async () => {
    const bodies = countRejections()
    await readyToDecide()
    fireEvent.click(rejectButton())
    fireEvent.change(reasonField(), { target: { value: 'Not this one.' } })
    fireEvent.click(within(dialog()).getByRole('button', { name: 'Cancel' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(bodies).toHaveLength(0)
  })
})

describe('diff accessibility', () => {
  it('lets the keyboard reach the sideways-scrolling diff (axe scrollable-region-focusable)', async () => {
    renderPage()
    const file = await screen.findByRole('region', { name: 'demo/PaymentsApi/src/Services/PaymentProcessor.cs' })
    const scroller = within(file).getByRole('group', { name: 'demo/PaymentsApi/src/Services/PaymentProcessor.cs' })
    expect(scroller).toHaveAttribute('tabindex', '0')
    expect(scroller).toContainElement(within(file).getByRole('list', { name: /^Changes in/ }))
  })
})
