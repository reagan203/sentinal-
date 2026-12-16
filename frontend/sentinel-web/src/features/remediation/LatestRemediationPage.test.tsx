import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, Route, Routes, useParams } from 'react-router'
import { remediation } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import LatestRemediationPage from './LatestRemediationPage'

const api = (path: string) => `*/api/v1${path}`

function FixPage() {
  return <p>Fix {useParams().remediationId}</p>
}

function renderAt(path = '/remediations') {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/remediations" element={<LatestRemediationPage />} />
          <Route path="/remediations/:remediationId" element={<FixPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

describe('LatestRemediationPage', () => {
  it('opens the latest fix', async () => {
    renderAt()
    expect(await screen.findByText(`Fix ${remediation.id}`)).toBeInTheDocument()
  })

  it('says so when no fix has been proposed yet', async () => {
    server.use(http.get(api('/incidents/:id/remediations'), () => HttpResponse.json([])))
    renderAt()
    expect(await screen.findByRole('heading', { name: 'No fix proposed yet' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Back to overview' })).toHaveAttribute('href', '/overview')
  })

  it('reports a failure to look up the incidents', async () => {
    server.use(http.get(api('/incidents'), () => HttpResponse.json({ title: 'Boom' }, { status: 500 })))
    renderAt()
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the latest fix.')
  })
})
