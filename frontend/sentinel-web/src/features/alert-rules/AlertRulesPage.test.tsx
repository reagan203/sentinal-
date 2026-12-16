import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter } from 'react-router'
import type { User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, detectionRules, IDS, loginResponseFor, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import AlertRulesPage from './AlertRulesPage'

const api = (path: string) => `*/api/v1${path}`

function renderPage(user: User = approver, path = '/alert-rules') {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AuthProvider>
        <MemoryRouter initialEntries={[path]}>
          <AlertRulesPage />
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const errorRate = () => screen.findByRole('form', { name: 'Error rate' })
const type = (form: HTMLElement, label: string, value: string) =>
  fireEvent.change(within(form).getByLabelText(label), { target: { value } })
const save = (form: HTMLElement) => fireEvent.click(within(form).getByRole('button', { name: 'Save' }))

describe('AlertRulesPage', () => {
  it('lists every rule with its saved values', async () => {
    renderPage()
    const form = await errorRate()
    expect(within(form).getByLabelText('Limit (%)')).toHaveValue('10')
    expect(within(form).getByLabelText('Minutes in a row')).toHaveValue('2')
    expect(within(form).getByLabelText('Minimum requests a minute')).toHaveValue('100')
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled()
    expect(within(screen.getByRole('form', { name: 'Response time (p95)' })).getByLabelText('Limit (ms)')).toHaveValue('2000')
    expect(screen.getByRole('form', { name: 'Connection pool' })).toBeInTheDocument()
  })

  it('saves one rule and shows what the server stored', async () => {
    const sent: unknown[] = []
    server.events.on('request:start', async ({ request }) => {
      if (request.method === 'PUT') sent.push([new URL(request.url).pathname, await request.clone().json()])
    })
    renderPage()
    const form = await errorRate()
    type(form, 'Limit (%)', '7')
    fireEvent.click(within(form).getByLabelText('Rule is on'))
    save(form)
    expect(await within(form).findByText('Saved.')).toBeInTheDocument()
    server.events.removeAllListeners()
    expect(sent).toEqual([
      [
        `/api/v1/services/${IDS.service}/detection-rules/${detectionRules[0].id}`,
        { threshold: 0.07, minRequests: 100, windows: 2, enabled: false },
      ],
    ])
    expect(within(form).getByLabelText('Limit (%)')).toHaveValue('7')
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled()
    expect(screen.getByText('Off')).toBeInTheDocument()
  })

  it('explains a wrong value without calling the API, and can undo it', async () => {
    let calls = 0
    server.use(http.put(api('/services/:id/detection-rules/:ruleId'), () => { calls++; return HttpResponse.json({}) }))
    renderPage()
    const form = await errorRate()
    type(form, 'Minutes in a row', '11')
    save(form)
    expect(within(form).getByLabelText('Minutes in a row')).toBeInvalid()
    expect(within(form).getByText('Enter a whole number from 1 to 10.')).toBeInTheDocument()
    expect(calls).toBe(0)
    fireEvent.click(within(form).getByRole('button', { name: 'Undo changes' }))
    expect(within(form).getByLabelText('Minutes in a row')).toHaveValue('2')
  })

  it('keeps the edit when saving fails', async () => {
    server.use(http.put(api('/services/:id/detection-rules/:ruleId'), () => new HttpResponse(null, { status: 500 })))
    renderPage()
    const form = await errorRate()
    type(form, 'Limit (%)', '20')
    save(form)
    expect(await within(form).findByRole('alert')).toHaveTextContent('Could not save the rule (HTTP 500). Try again.')
    expect(within(form).getByLabelText('Limit (%)')).toHaveValue('20')
  })

  it('is read-only for a Viewer', async () => {
    renderPage(viewer)
    expect(await screen.findByText('100 requests a minute')).toBeInTheDocument()
    expect(screen.getByText(/Changing a rule needs the Approver role/)).toBeInTheDocument()
    expect(screen.queryByRole('form')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument()
  })

  it('says so when the service in the link does not exist', async () => {
    renderPage(approver, '/alert-rules?service=nope')
    expect(await screen.findByRole('heading', { name: 'Service not found' })).toBeInTheDocument()
  })
})
