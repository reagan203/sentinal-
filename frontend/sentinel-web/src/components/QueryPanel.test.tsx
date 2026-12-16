import { fireEvent, render, screen } from '@testing-library/react'
import { ApiError } from '@/api/http'
import QueryPanel from './QueryPanel'

const query = (overrides: Partial<Parameters<typeof QueryPanel<string>>[0]['query']>) => ({
  data: undefined as string | undefined,
  isError: false,
  isFetching: false,
  refetch: vi.fn(),
  ...overrides,
})

const problem = (detail?: string, title = 'Service Unavailable') =>
  new ApiError('503', 503, null, { type: 'about:blank', title, status: 503, detail })

describe('QueryPanel (UI-T34)', () => {
  it('announces loading', () => {
    render(<QueryPanel name="incidents" query={query({})}>{(data) => data}</QueryPanel>)
    expect(screen.getByRole('status')).toHaveTextContent('Loading incidents…')
  })

  it("shows the API's problem detail with a Retry that refetches the query", () => {
    const q = query({ isError: true, error: problem('The metrics store is not answering.') })
    render(<QueryPanel name="incidents" query={q}>{(data) => data}</QueryPanel>)
    const alert = screen.getByRole('alert')
    expect(alert).toHaveTextContent('Could not load incidents.')
    expect(alert).toHaveTextContent('The metrics store is not answering.')
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }))
    expect(q.refetch).toHaveBeenCalledTimes(1)
  })

  it('falls back to the problem title, and to nothing for a non-API error', () => {
    const { rerender } = render(
      <QueryPanel name="incidents" query={query({ isError: true, error: problem(undefined) })}>{(d) => d}</QueryPanel>,
    )
    expect(screen.getByRole('alert')).toHaveTextContent('Service Unavailable')
    rerender(<QueryPanel name="incidents" query={query({ isError: true, error: new TypeError('x') })}>{(d) => d}</QueryPanel>)
    expect(screen.getByRole('alert')).toHaveTextContent(/^Could not load incidents\.Retry$/)
  })

  it('keeps the last data when a refresh fails, and disables Retry while fetching', () => {
    render(
      <QueryPanel name="incidents" query={query({ data: 'old rows', isError: true, isFetching: true })}>
        {(data) => <p>{data}</p>}
      </QueryPanel>,
    )
    expect(screen.getByRole('alert')).toHaveTextContent('Could not refresh incidents. Showing the last known data.')
    expect(screen.getByText('old rows')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Retry' })).toBeDisabled()
  })
})
