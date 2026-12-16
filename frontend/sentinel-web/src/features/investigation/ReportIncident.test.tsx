import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes, useParams } from 'react-router'
import type { User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, IDS, incidentDetail, loginResponseFor, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import ReportIncident from './ReportIncident'

const api = (path: string) => `*/api/v1${path}`
const services = [
  { id: IDS.service, name: 'payments-api' },
  { id: '5e6d0a2b-0000-4000-8000-000000000102', name: 'ledger-api' },
]

function Opened() {
  return <p>Opened {useParams().id}</p>
}

function renderFor(user: User = approver) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  render(
    <QueryClientProvider client={new QueryClient()}>
      <AuthProvider>
        <MemoryRouter>
          <Routes>
            <Route path="/" element={<ReportIncident services={services} />} />
            <Route path="/incidents/:id" element={<Opened />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

function openDialog() {
  fireEvent.click(screen.getByRole('button', { name: 'Report an incident' }))
  return within(screen.getByRole('dialog', { name: 'Report an incident' }))
}

describe('ReportIncident', () => {
  it('creates the incident once and opens it', async () => {
    const sent: unknown[] = []
    server.use(
      http.post(api('/incidents'), async ({ request }) => {
        sent.push(await request.json())
        return HttpResponse.json({ ...incidentDetail, key: 'INC-2001', state: 'Detected' }, { status: 201 })
      }),
    )
    renderFor()
    const dialog = openDialog()
    fireEvent.change(dialog.getByLabelText('Service'), { target: { value: services[1].id } })
    fireEvent.change(dialog.getByLabelText('What is wrong'), { target: { value: '  Refunds are slow ' } })
    fireEvent.change(dialog.getByLabelText('Severity'), { target: { value: 'High' } })
    fireEvent.click(dialog.getByRole('button', { name: 'Report incident' }))
    expect(await screen.findByText('Opened INC-2001')).toBeInTheDocument()
    expect(sent).toEqual([{ serviceId: services[1].id, title: 'Refunds are slow', severity: 'High' }])
  })

  it('asks for a title before calling the API', () => {
    renderFor()
    const dialog = openDialog()
    fireEvent.click(dialog.getByRole('button', { name: 'Report incident' }))
    expect(dialog.getByLabelText('What is wrong')).toBeInvalid()
    expect(dialog.getByText('Say what is wrong.')).toBeInTheDocument()
  })

  it('explains a failure in the dialog and keeps the text', async () => {
    server.use(http.post(api('/incidents'), () => new HttpResponse(null, { status: 404 })))
    renderFor()
    const dialog = openDialog()
    fireEvent.change(dialog.getByLabelText('What is wrong'), { target: { value: 'Refunds are slow' } })
    fireEvent.click(dialog.getByRole('button', { name: 'Report incident' }))
    expect(await dialog.findByRole('alert')).toHaveTextContent('This service no longer exists.')
    expect(dialog.getByLabelText('What is wrong')).toHaveValue('Refunds are slow')
  })

  it('is not offered to a Viewer', () => {
    renderFor(viewer)
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })
})
