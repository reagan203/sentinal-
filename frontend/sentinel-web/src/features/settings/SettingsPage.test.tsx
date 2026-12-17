import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import type { UpdateSettingsRequest, User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, loginResponseFor, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import { mockSettings } from '@/mocks/settings'
import SettingsPage from './SettingsPage'

const path = '*/api/v1/settings'

function renderAs(user: User) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <SettingsPage />
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const form = (name: string) => screen.findByRole('form', { name })
const save = (group: HTMLElement) => fireEvent.click(within(group).getByRole('button', { name: /^Save/ }))

describe('Settings page (PL-25)', () => {
  it('shows a Viewer nothing and asks the API for nothing', () => {
    let asked = false
    server.use(http.get(path, () => { asked = true; return HttpResponse.json(mockSettings('')) }))
    renderAs(viewer)
    expect(screen.getByRole('heading', { name: 'Approvers only' })).toBeInTheDocument()
    expect(asked).toBe(false)
  })

  it('shows modes in plain words and which secrets are set', async () => {
    renderAs(approver)
    const telemetry = within(await form('Telemetry'))
    expect(telemetry.getByLabelText('Telemetry')).toHaveDisplayValue('Simulated')
    const secrets = within(screen.getByRole('list', { name: 'Secrets' }))
    expect(secrets.getByText('Sign-in key').closest('li')).toHaveTextContent(/SENTINEL_JWT_KEY.*Set$/)
    expect(secrets.getByText('Gemini API key').closest('li')).toHaveTextContent(/Not set$/)
    expect(secrets.queryByRole('textbox')).not.toBeInTheDocument()
  })

  it('sends only what changed, then says what must restart and what is still in use', async () => {
    let sent: UpdateSettingsRequest | undefined
    server.events.on('request:start', ({ request }) => {
      if (request.method === 'PATCH') void request.clone().json().then((body) => { sent = body as UpdateSettingsRequest })
    })
    renderAs(approver)
    const telemetry = await form('Telemetry')
    expect(within(telemetry).getByRole('button', { name: 'Save Telemetry' })).toBeDisabled()
    fireEvent.change(within(telemetry).getByLabelText('Telemetry'), { target: { value: 'Real' } })
    save(telemetry)

    expect(await screen.findByText(/^Restart needed: API and Worker/)).toBeInTheDocument()
    expect(sent).toEqual({ changes: [{ key: 'telemetry.mode', value: 'Real' }] })
    expect(telemetry).toHaveTextContent('In use until the restart: Simulated')
    expect(telemetry).toHaveTextContent(`Saved by ${approver.name}`)
    expect(within(telemetry).getByText('Saved.')).toBeInTheDocument()
  })

  it('goes back to the value of the environment', async () => {
    renderAs(approver)
    const telemetry = await form('Telemetry')
    fireEvent.change(within(telemetry).getByLabelText('Telemetry'), { target: { value: 'Real' } })
    save(telemetry)
    fireEvent.click(await within(telemetry).findByRole('button', { name: "Use the environment's value: Telemetry" }))
    await vi.waitFor(() => expect(within(telemetry).getByLabelText('Telemetry')).toHaveDisplayValue('Simulated'))
    expect(screen.queryByText(/^Restart needed:/)).not.toBeInTheDocument()
  })

  it('keeps the edit and marks the field when the server refuses it', async () => {
    renderAs(approver)
    const ai = await form('AI model')
    fireEvent.change(within(ai).getByLabelText('AI answers'), { target: { value: 'Real' } })
    save(ai)
    expect(await within(ai).findByRole('alert')).toHaveTextContent('Nothing was saved.')
    const field = within(ai).getByLabelText('AI answers')
    expect(field).toBeInvalid()
    expect(field).toHaveAccessibleDescription(/The worker has no Gemini API key/)
    expect(field).toHaveDisplayValue('Real')
  })

  it('shows the model of the chosen AI provider only', async () => {
    renderAs(approver)
    const ai = within(await form('AI model'))
    expect(ai.getByLabelText('Gemini model')).toBeInTheDocument()
    fireEvent.change(ai.getByLabelText('Provider'), { target: { value: 'Anthropic' } })
    expect(ai.getByLabelText('Anthropic model')).toHaveValue('claude-sonnet-5-5')
    expect(ai.queryByLabelText('Gemini model')).not.toBeInTheDocument()
  })

  it('says when the worker is not running', async () => {
    const data = mockSettings('')
    server.use(
      http.get(path, () =>
        HttpResponse.json({ ...data, hosts: data.hosts.map((host) => (host.name === 'Worker' ? { ...host, online: false } : host)) }),
      ),
    )
    renderAs(approver)
    const processes = within(await screen.findByRole('list', { name: 'Processes' }))
    expect(processes.getByRole('heading', { name: 'Worker' }).closest('li')).toHaveTextContent(/Not running.*Last heard from/)
    expect(processes.getByRole('heading', { name: 'API' }).closest('li')).toHaveTextContent(/prometheus:9090 unreachable.*Problem/)
  })
})
