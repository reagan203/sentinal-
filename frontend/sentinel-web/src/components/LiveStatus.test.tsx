import { render, screen } from '@testing-library/react'
import { LiveIndicator } from './LiveStatus'

describe('LiveIndicator', () => {
  it('draws nothing while live, but tells screen readers', () => {
    render(<LiveIndicator status="live" />)
    expect(screen.getByRole('status')).toHaveTextContent('Live updates on')
    expect(screen.getByRole('status')).toHaveClass('sr-only')
  })

  it.each([
    ['disconnected', /Live updates disconnected/],
    ['reconnecting', /Reconnecting to live updates/],
    ['synced', /Missed updates have been loaded/],
  ] as const)('shows %s on screen and never claims live', (status, text) => {
    render(<LiveIndicator status={status} />)
    expect(screen.getByRole('status')).toHaveTextContent(text)
    expect(screen.getByRole('status')).not.toHaveTextContent('Live updates on')
    expect(screen.getByRole('status')).not.toHaveClass('sr-only')
  })

  it('shows on screen when the stream is lost and the page is polling', () => {
    render(<LiveIndicator status="unavailable" />)
    expect(screen.getByRole('status')).toHaveTextContent('Live updates unavailable, refreshing every 30 s')
    expect(screen.getByRole('status')).not.toHaveClass('sr-only')
  })
})
