import { render, screen } from '@testing-library/react'
import PageHeader from './PageHeader'

describe('PageHeader', () => {
  it('renders the title as a level-1 heading and shows the description', () => {
    render(
      <PageHeader title="Overview" description="Service health and active incidents." />,
    )

    expect(
      screen.getByRole('heading', { level: 1, name: 'Overview' }),
    ).toBeInTheDocument()
    expect(screen.getByText('Service health and active incidents.')).toBeInTheDocument()
  })

  it('renders optional meta children when provided', () => {
    render(
      <PageHeader title="Investigation" description="Timeline and evidence.">
        <span>INC-1042</span>
      </PageHeader>,
    )

    expect(screen.getByText('INC-1042')).toBeInTheDocument()
  })

  it('omits the meta region when no children are passed', () => {
    const { container } = render(<PageHeader title="History" description="Resolved incidents." />)

    // Only the heading + description paragraph; no extra meta wrapper div.
    expect(container.querySelectorAll('div').length).toBe(0)
  })
})
