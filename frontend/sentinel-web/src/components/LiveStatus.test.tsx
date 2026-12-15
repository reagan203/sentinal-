import { render, screen } from '@testing-library/react'
import { LiveIndicator } from './LiveStatus'

describe('LiveIndicator', () => {
  it('draws nothing while live, but tells screen readers', () => {
    render(<LiveIndicator status="live" />)
    expect(screen.getByRole('status')).toHaveTextContent('Live updates on')
    expect(screen.getByRole('status')).toHaveClass('sr-only')
  })

  it('shows on screen when the stream is lost and the page is polling', () => {
    render(<LiveIndicator status="unavailable" />)
    expect(screen.getByRole('status')).toHaveTextContent('Live updates unavailable, refreshing every 30 s')
    expect(screen.getByRole('status')).not.toHaveClass('sr-only')
  })
})
