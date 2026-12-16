import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import type { IncidentSummary } from '@/api/generated/model'
import { buildIncidentOverview } from '@/mocks/fixtures'
import { statusGroups } from '@/lib/incident-state'
import { readHistoryQuery } from '../history/history-query'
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

const countsOf = (...incidents: IncidentSummary[]) => buildIncidentOverview(incidents).counts

describe('CaseStats', () => {
  it('opens History filtered to exactly the cases a tile counts', () => {
    render(
      <MemoryRouter>
        <CaseStats counts={countsOf(incident({ severity: 'Critical' }))} />
      </MemoryRouter>,
    )
    const query = (name: string) =>
      readHistoryQuery(new URL(screen.getByRole<HTMLAnchorElement>('link', { name }).href).searchParams)
    expect(query('Open active incidents')).toMatchObject({ status: statusGroups.active.states, severity: undefined, ignored: [] })
    expect(query('Open critical active')).toMatchObject({ status: statusGroups.active.states, severity: 'Critical' })
    expect(query('Open awaiting approval').status).toEqual(['AwaitingApproval', 'AwaitingProductionApproval'])
    expect(query('Open resolved or closed').status).toEqual(['Resolved', 'Closed'])
  })

  it('UI-T31: each status row opens History filtered to that status', () => {
    render(
      <MemoryRouter>
        <CaseLists overview={buildIncidentOverview([incident({ state: 'Resolved' }), incident({ state: 'AwaitingApproval' })])} />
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
        <CaseStats counts={countsOf(incident({ severity: 'Critical' }))} />
      </MemoryRouter>,
    )
    const tile = () => screen.getByText('Critical active', { selector: 'dt' }).closest('[data-tone]')
    expect(tile()).toHaveClass('siren')
    unmount()

    render(
      <MemoryRouter>
        <CaseStats counts={countsOf(incident({}))} />
      </MemoryRouter>,
    )
    expect(tile()).not.toHaveClass('siren')
  })
})
