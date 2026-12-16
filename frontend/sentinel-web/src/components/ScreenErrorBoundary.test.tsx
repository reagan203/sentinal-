import { render, screen } from '@testing-library/react'
import { lazy, Suspense } from 'react'
import { ScreenErrorBoundary } from './ScreenErrorBoundary'

describe('ScreenErrorBoundary', () => {
  it('offers a reload when the code of a screen can no longer be downloaded', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined)
    const Gone = lazy(() => Promise.reject(new Error('Failed to fetch dynamically imported module')))
    render(
      <ScreenErrorBoundary>
        <Suspense fallback="Loading">
          <Gone />
        </Suspense>
      </ScreenErrorBoundary>,
    )
    expect(await screen.findByRole('alert')).toHaveTextContent('This page could not be shown')
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument()
    log.mockRestore()
  })
})
