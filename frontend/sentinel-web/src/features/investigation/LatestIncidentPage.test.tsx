import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes, useParams } from 'react-router'
import type { IncidentSummary } from '@/api/generated/model'
import { incidentSummary } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import LatestIncidentPage from './LatestIncidentPage'

const api = (path: string) => `*/api/v1${path}`

function CasePage() {
  return <p>Case {useParams().incidentId}</p>
}

function serve(items: IncidentSummary[]) {
  server.use(http.get(api('/incidents'), () => HttpResponse.json({ items, page: 1, pageSize: 20, total: items.length })))
}

function renderPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/incidents']}>
        <Routes>
          <Route path="/incidents" element={<LatestIncidentPage />} />
          <Route path="/incidents/:incidentId" element={<CasePage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

describe('LatestIncidentPage', () => {
  it('opens the newest open incident, before a newer closed one', async () => {
    serve([
      { ...incidentSummary, key: 'INC-9', state: 'Resolved' },
      { ...incidentSummary, key: 'INC-8', state: 'Investigating' },
      { ...incidentSummary, key: 'INC-7', state: 'Detected' },
    ])
    renderPage()
    expect(await screen.findByText('Case INC-8')).toBeInTheDocument()
  })

  it('opens the newest incident when every one is closed', async () => {
    serve([
      { ...incidentSummary, key: 'INC-9', state: 'Resolved' },
      { ...incidentSummary, key: 'INC-8', state: 'Closed' },
    ])
    renderPage()
    expect(await screen.findByText('Case INC-9')).toBeInTheDocument()
  })

  it('says so when there is no incident yet', async () => {
    serve([])
    renderPage()
    expect(await screen.findByRole('heading', { name: 'No incidents yet' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Back to overview' })).toHaveAttribute('href', '/overview')
  })

  it('reports a failure to look up the incidents', async () => {
    server.use(http.get(api('/incidents'), () => HttpResponse.json({ title: 'Boom' }, { status: 500 })))
    renderPage()
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the latest incident.')
  })
})
