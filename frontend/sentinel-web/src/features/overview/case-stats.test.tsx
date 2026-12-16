import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import type { IncidentSummary } from '@/api/generated/model'
import { CaseLists, CaseStats } from './IncidentOverview'

let n = 0
function incident(overrides: Partial<IncidentSummary>): IncidentSummary {
  n += 1
  return {
    id: `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`,
    key: `INC-${n}`,
    title: `Incident ${n}`,
    serviceName: 'payments-api',
    severity: 'High',
    state: 'Investigating',
    startedAt: `2026-11-28T14:${String(n).padStart(2, '0')}:00Z`,
    resolvedAt: null,
    ...overrides,
  } as IncidentSummary
}

describe('CaseStats', () => {
  it('links each tile to where it can be acted on', () => {
    const critical = incident({ severity: 'Critical' })
    render(
      <MemoryRouter>
        <CaseStats incidents={[critical]} />
      </MemoryRouter>,
    )
    expect(screen.getByRole('link', { name: 'Open critical active' })).toHaveAttribute('href', `/incidents/${critical.key}`)
    expect(screen.getByRole('link', { name: 'Open active incidents' })).toHaveAttribute('href', '/history')
    expect(screen.getByRole('link', { name: 'Open awaiting approval' })).toHaveAttribute(
      'href',
      '/history',
    )
  })

  it('UI-T31: each status row opens History filtered to that status', () => {
    render(
      <MemoryRouter>
        <CaseLists incidents={[incident({ state: 'Resolved' }), incident({ state: 'AwaitingApproval' })]} />
      </MemoryRouter>,
    )
    expect(screen.getByRole('link', { name: 'Open resolved cases' })).toHaveAttribute('href', '/history?status=Resolved')
    expect(screen.getByRole('link', { name: /^Open awaiting approval cases$/i })).toHaveAttribute(
      'href',
      '/history?status=AwaitingApproval',
    )
  })

  it('puts the siren on the Critical active tile only while something is critical', () => {
    const { unmount } = render(
      <MemoryRouter>
        <CaseStats incidents={[incident({ severity: 'Critical' })]} />
      </MemoryRouter>,
    )
    const tile = () => screen.getByText('Critical active', { selector: 'dt' }).closest('[data-tone]')
    expect(tile()).toHaveClass('siren')
    unmount()

    render(
      <MemoryRouter>
        <CaseStats incidents={[incident({})]} />
      </MemoryRouter>,
    )
    expect(tile()).not.toHaveClass('siren')
  })
})
