import { http, HttpResponse } from 'msw'
import type { IncidentSummary, PagedIncidentSummary, Remediation } from '@/api/generated/model'
import { incidentSummary, remediation } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import { findLatestRemediation, latestRemediation } from './latest'

const api = (path: string) => `*/api/v1${path}`

const fix = (overrides: Partial<Remediation>): Remediation => ({ ...remediation, ...overrides })
const incident = (overrides: Partial<IncidentSummary>): IncidentSummary => ({ ...incidentSummary, ...overrides })

/** Serves these incidents (newest first, as the API does) and each incident's fixes by key. */
function serve(incidents: IncidentSummary[], fixesByKey: Record<string, Remediation[]>) {
  const requested: string[] = []
  server.use(
    http.get(api('/incidents'), () =>
      HttpResponse.json<PagedIncidentSummary>({ items: incidents, page: 1, pageSize: 20, total: incidents.length }),
    ),
    http.get(api('/incidents/:id/remediations'), ({ params }) => {
      requested.push(String(params.id))
      return HttpResponse.json(fixesByKey[String(params.id)] ?? [])
    }),
  )
  return requested
}

describe('latestRemediation', () => {
  it('picks the highest attempt, which is the only one that can still be decided', () => {
    const first = fix({ id: '00000000-0000-4000-8000-000000000001', attempt: 1 })
    const second = fix({ id: '00000000-0000-4000-8000-000000000002', attempt: 2, status: 'Proposed' })
    expect(latestRemediation([second, first])?.id).toBe(second.id)
    expect(latestRemediation([first, second])?.id).toBe(second.id)
  })

  it('breaks a tie on attempt by the newer fix', () => {
    const older = fix({ id: '00000000-0000-4000-8000-000000000001', createdAt: '2026-12-15T10:00:00Z' })
    const newer = fix({ id: '00000000-0000-4000-8000-000000000002', createdAt: '2026-12-15T10:05:00Z' })
    expect(latestRemediation([newer, older])?.id).toBe(newer.id)
  })

  it('skips a rollback, which Deployments shows instead', () => {
    const rollback = fix({ id: '00000000-0000-4000-8000-000000000003', kind: 'Rollback', attempt: 9 })
    expect(latestRemediation([rollback, fix({ attempt: 1 })])?.id).toBe(remediation.id)
    expect(latestRemediation([rollback])).toBeUndefined()
  })

  it('has nothing for an incident without a fix', () => {
    expect(latestRemediation([])).toBeUndefined()
  })
})

describe('findLatestRemediation', () => {
  it('returns the fix of the newest incident that has one', async () => {
    const requested = serve(
      [incident({ key: 'INC-3', state: 'Investigating' }), incident({ key: 'INC-2', state: 'AwaitingApproval' })],
      { 'INC-2': [fix({ attempt: 1 })] },
    )
    expect((await findLatestRemediation())?.id).toBe(remediation.id)
    expect(requested).toEqual(['INC-3', 'INC-2'])
  })

  it('prefers an open incident over a newer closed one', async () => {
    const closedFix = fix({ id: '00000000-0000-4000-8000-0000000000c1' })
    const openFix = fix({ id: '00000000-0000-4000-8000-0000000000a1' })
    serve([incident({ key: 'INC-9', state: 'Resolved' }), incident({ key: 'INC-8', state: 'AwaitingApproval' })], {
      'INC-9': [closedFix],
      'INC-8': [openFix],
    })
    expect((await findLatestRemediation())?.id).toBe(openFix.id)
  })

  it('falls back to a closed incident when no open one has a fix', async () => {
    const closedFix = fix({ id: '00000000-0000-4000-8000-0000000000c1' })
    serve([incident({ key: 'INC-9', state: 'Investigating' }), incident({ key: 'INC-7', state: 'Resolved' })], {
      'INC-7': [closedFix],
    })
    expect((await findLatestRemediation())?.id).toBe(closedFix.id)
  })

  it('is null when no incident has a fix yet', async () => {
    serve([incident({ key: 'INC-9', state: 'Investigating' })], {})
    expect(await findLatestRemediation()).toBeNull()
  })
})
