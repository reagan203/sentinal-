import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import type { IncidentState, User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, IDS, incidentDetail, loginResponseFor, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import IncidentActions from './IncidentActions'

const api = (path: string) => `*/api/v1${path}`

function renderFor(state: IncidentState, user: User = approver) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  render(
    <QueryClientProvider client={new QueryClient()}>
      <AuthProvider>
        <IncidentActions incidentId={IDS.incident} state={state} />
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const dialog = () => screen.getByRole('dialog', { name: 'Close this incident' })
const openClose = () => fireEvent.click(screen.getByRole('button', { name: 'Close incident' }))
const confirm = () => fireEvent.click(within(dialog()).getByRole('button', { name: 'Close incident' }))

describe('IncidentActions', () => {
  it('starts the investigation of a detected incident once', async () => {
    const calls: string[] = []
    server.use(
      http.post(api('/incidents/:id/investigate'), ({ params }) => {
        calls.push(String(params.id))
        return HttpResponse.json({ id: '1', status: 'queued' }, { status: 202 })
      }),
    )
    renderFor('Detected')
    fireEvent.click(screen.getByRole('button', { name: 'Start investigation' }))
    expect(await screen.findByRole('button', { name: 'Investigation queued' })).toBeDisabled()
    expect(calls).toEqual([IDS.incident])
  })

  it.each(['Detected', 'Resolved', 'Escalated', 'NeedsHumanInvestigation'] as const)('closes a %s incident after asking', async (state) => {
    let calls = 0
    server.use(
      http.post(api('/incidents/:id/close'), () => {
        calls++
        return HttpResponse.json({ ...incidentDetail, state: 'Closed' })
      }),
    )
    renderFor(state)
    openClose()
    expect(dialog()).toHaveTextContent('A closed incident cannot be reopened.')
    expect(calls).toBe(0)
    confirm()
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(calls).toBe(1)
  })

  it('sends the reason when one is given', async () => {
    const sent: unknown[] = []
    server.use(
      http.post(api('/incidents/:id/close'), async ({ request }) => {
        sent.push(await request.json())
        return HttpResponse.json({ ...incidentDetail, state: 'Closed' })
      }),
    )
    renderFor('Detected')
    openClose()
    expect(dialog()).toHaveTextContent('For a false alarm or a duplicate')
    fireEvent.change(within(dialog()).getByLabelText('Reason (optional)'), { target: { value: ' Load test. ' } })
    confirm()
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(sent).toEqual([{ reason: 'Load test.' }])
  })

  it('explains a 409 in the dialog', async () => {
    server.use(
      http.post(api('/incidents/:id/close'), () =>
        HttpResponse.json(
          { title: 'Conflict', status: 409, detail: 'The incident changed to Closed while closing.' },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    renderFor('Resolved')
    openClose()
    confirm()
    expect(await within(dialog()).findByRole('alert')).toHaveTextContent('The incident changed to Closed while closing.')
  })

  it('offers nothing while Sentinel is working, and never to a Viewer', () => {
    renderFor('Investigating')
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
    renderFor('Escalated', viewer)
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })
})
