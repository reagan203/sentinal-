import { fireEvent, render, screen, within } from '@testing-library/react'
import { buildTimeline } from '@/mocks/fixtures'
import { parseIncidentEvent } from '@/realtime/events.schema'
import TimelinePanel from './TimelinePanel'

const recorded = buildTimeline().map(parseIncidentEvent)
const lines = () => within(screen.getByRole('list', { name: 'Incident timeline' })).getAllByRole('listitem')

describe('TimelinePanel terminal', () => {
  it('prints one tagged line per event', () => {
    render(<TimelinePanel events={recorded.slice(0, 3)} />)
    expect(lines()).toHaveLength(3)
    expect(lines()[0]).toHaveTextContent(/DETECT.*Incident detected/)
  })

  it('filters lines by channel and shows the count', () => {
    render(<TimelinePanel events={recorded} />)
    fireEvent.click(screen.getByRole('button', { name: 'Evidence' }))
    expect(screen.getByRole('button', { name: 'Evidence' })).toHaveAttribute('aria-pressed', 'true')
    for (const line of lines()) expect(line).toHaveTextContent('EVIDENCE')
    expect(screen.getByText(new RegExp(`of ${recorded.length} lines`))).toBeInTheDocument()
  })

  it('offers a jump to new lines while paused, and resumes following', () => {
    const { rerender } = render(<TimelinePanel events={recorded.slice(0, 3)} />)
    fireEvent.click(screen.getByRole('button', { name: 'Pause following new events' }))

    rerender(<TimelinePanel events={recorded.slice(0, 5)} />)
    fireEvent.click(screen.getByRole('button', { name: '2 new lines' }))

    expect(screen.queryByRole('button', { name: /new lines/ })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Pause following new events' })).toBeInTheDocument()
  })
})
