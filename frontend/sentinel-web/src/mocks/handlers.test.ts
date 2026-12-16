import { http, HttpResponse } from 'msw'
import {
  getCurrentUser,
  getDeployment,
  getDeploymentVerification,
  getIncident,
  getIncidentAgentRuns,
  getIncidentEvidence,
  getIncidentFindings,
  getIncidentRemediations,
  getIncidentReport,
  getIncidentTimeline,
  getRemediation,
  getRemediationPipeline,
  getRemediationValidation,
  getService,
  getServiceHealth,
  getServiceMetrics,
  listEnvironments,
  listIncidents,
  listServiceDeployments,
  login,
} from '@/api/generated'
import { ApiError, setTokenProvider } from '@/api/http'
import { server } from '@/mocks/server'
import { IDS, INCIDENT_KEY, REMEDIATION_ID, approver, mockTokenFor } from '@/mocks/fixtures'

const BASE = 'http://localhost:8080/api/v1'

async function expectApiError(promise: Promise<unknown>): Promise<ApiError> {
  try {
    await promise
  } catch (error) {
    if (error instanceof ApiError) return error
    throw error
  }
  throw new Error('Expected an ApiError')
}

afterEach(() => setTokenProvider({ getToken: () => null }))

describe('incident lookup', () => {
  it('resolves an incident by key (INC-1042)', async () => {
    const incident = await getIncident(INCIDENT_KEY)
    expect(incident.key).toBe(INCIDENT_KEY)
    expect(incident.serviceName).toBe('payments-api')
  })

  it('resolves the same incident by UUID', async () => {
    const incident = await getIncident(IDS.incident)
    expect(incident.id).toBe(IDS.incident)
    expect(incident.key).toBe(INCIDENT_KEY)
  })

  it('returns a 404 ProblemDetails for an unknown incident', async () => {
    const error = await expectApiError(getIncident('INC-9999'))
    expect(error.status).toBe(404)
    expect(error.problem?.title).toBe('Not Found')
    expect(error.traceId).toBeDefined()
  })
})

describe('incident list: pagination and filtering', () => {
  it('returns the paged incident summary', async () => {
    const page = await listIncidents({ page: 1, pageSize: 20 })
    expect(page.total).toBe(1)
    expect(page.items).toHaveLength(1)
    expect(page.items[0].key).toBe(INCIDENT_KEY)
  })

  it('filters out non-matching severity', async () => {
    const page = await listIncidents({ severity: 'Low' })
    expect(page.total).toBe(0)
    expect(page.items).toHaveLength(0)
  })

  it('rejects an out-of-range pageSize with 400', async () => {
    const error = await expectApiError(listIncidents({ pageSize: 200 }))
    expect(error.status).toBe(400)
    expect(error.fieldErrors?.pageSize).toBeDefined()
  })
})

describe('timeline afterSequence filtering', () => {
  it('returns all 64 synthesised events with no filter', async () => {
    const events = await getIncidentTimeline(INCIDENT_KEY)
    expect(events).toHaveLength(64)
    expect(events[0].sequence).toBe(1)
    expect(events[63].sequence).toBe(64)
  })

  it('returns only events after the given sequence', async () => {
    const events = await getIncidentTimeline(INCIDENT_KEY, { afterSequence: 60 })
    expect(events.map((e) => e.sequence)).toEqual([61, 62, 63, 64])
  })
})

describe('non-JSON responses', () => {
  it('serves the incident report as text/markdown', async () => {
    const response = await fetch(`${BASE}/incidents/${INCIDENT_KEY}/report`)
    expect(response.headers.get('content-type')).toContain('text/markdown')
    expect(await response.text()).toContain('# Incident INC-1042')
  })

  it('getIncidentReport returns markdown as a string', async () => {
    const report = await getIncidentReport(INCIDENT_KEY)
    expect(typeof report).toBe('string')
    expect(report).toContain('Root cause')
  })

  it('serves the remediation diff as text/x-diff', async () => {
    const response = await fetch(`${BASE}/remediations/${REMEDIATION_ID}/diff`)
    expect(response.headers.get('content-type')).toContain('text/x-diff')
    expect(await response.text()).toContain('await using')
  })
})

describe('fixture-shaped responses pass the generated Zod schemas', () => {
  it('returns evidence, findings and agent runs for the incident', async () => {
    const [evidence, findings, agents] = await Promise.all([
      getIncidentEvidence(INCIDENT_KEY),
      getIncidentFindings(INCIDENT_KEY),
      getIncidentAgentRuns(INCIDENT_KEY),
    ])
    expect(evidence.length).toBeGreaterThan(0)
    expect(findings.some((f) => f.kind === 'RootCause')).toBe(true)
    expect(agents.every((a) => a.status === 'Succeeded')).toBe(true)
  })

  it('returns the remediation, its validation and pipeline', async () => {
    const [remediations, remediation, validation, pipeline] = await Promise.all([
      getIncidentRemediations(INCIDENT_KEY),
      getRemediation(REMEDIATION_ID),
      getRemediationValidation(REMEDIATION_ID),
      getRemediationPipeline(REMEDIATION_ID),
    ])
    expect(remediations[0].id).toBe(REMEDIATION_ID)
    expect(remediation.status).toBe('Validated')
    expect(validation[0].outcome).toBe('Passed')
    expect(pipeline.pullRequest?.number).toBe(57)
  })

  it('returns environments, service, health, metrics and deployments', async () => {
    const [environments, service, health, metrics, deployments] = await Promise.all([
      listEnvironments(),
      getService(IDS.service),
      getServiceHealth(IDS.service, { environment: 'production' }),
      getServiceMetrics(IDS.service, { name: 'error_rate' }),
      listServiceDeployments(IDS.service),
    ])
    expect(environments).toHaveLength(2)
    expect(service.name).toBe('payments-api')
    expect(health.serviceId).toBe(IDS.service)
    expect(metrics.name).toBe('error_rate')
    expect(metrics.points.length).toBeGreaterThan(0)
    expect(deployments.length).toBe(2)
  })

  it('returns a deployment and its verification', async () => {
    const deployment = await getDeployment('d3a10000-0000-4000-8000-000000000041')
    expect(deployment.version).toBe('1.4.1')
    const verification = await getDeploymentVerification('d3a10000-0000-4000-8000-000000000041')
    expect(verification.result).toBe('Passed')
  })
})

describe('auth', () => {
  it('logs in a seeded user and returns their role', async () => {
    const result = await login({ email: 'approver@acme.test', password: 'whatever' })
    expect(result.user.role).toBe('Approver')
    expect(result.accessToken).toContain('mock-jwt')
  })

  it('rejects an unknown user with 401', async () => {
    const error = await expectApiError(login({ email: 'nobody@acme.test', password: 'x' }))
    expect(error.status).toBe(401)
  })

  it('returns the current user when a token is supplied', async () => {
    setTokenProvider({ getToken: () => mockTokenFor(approver) })
    const user = await getCurrentUser()
    expect(user.email).toBe('approver@acme.test')
  })

  it('returns 401 from /auth/me without a token', async () => {
    const error = await expectApiError(getCurrentUser())
    expect(error.status).toBe(401)
  })
})

describe('metric name validation (direct request)', () => {
  it('returns 400 problem+json when name is missing', async () => {
    const response = await fetch(`${BASE}/services/${IDS.service}/metrics`)
    expect(response.status).toBe(400)
    expect(response.headers.get('content-type')).toContain('application/problem+json')
  })
})

describe('MSW interception and handler reset', () => {
  it('honours a per-test handler override', async () => {
    server.use(
      http.get('*/api/v1/incidents/:id', () =>
        HttpResponse.json(
          { title: 'Service Unavailable', status: 503 },
          { status: 503, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    const error = await expectApiError(getIncident(INCIDENT_KEY))
    expect(error.status).toBe(503)
  })

  it('restores the default handler after reset', async () => {
    // resetHandlers() in afterEach undid the override above.
    const incident = await getIncident(INCIDENT_KEY)
    expect(incident.key).toBe(INCIDENT_KEY)
  })
})
