/**
 * MSW REST handlers backed by the INC-1042 fixture (UI-03.3A).
 *
 * Paths are matched with a leading wildcard so handlers work against the default dev base URL
 * (http://localhost:8080/api/v1) and any VITE_API_BASE_URL that ends in /api/v1. Responses use
 * the OpenAPI DTO shapes built in fixtures.ts; errors are RFC 9457 application/problem+json.
 */
import { http, HttpResponse } from 'msw'
import type {
  Approval,
  ConnectRepositoryRequest,
  CreateIncidentRequest,
  CreateServiceRequest,
  CreateUserRequest,
  DetectionRule,
  PagedIncidentSummary,
  PagedProject,
  PagedUser,
  ProjectDetail,
  Remediation,
  Rollback,
  RollbackRequest,
  Service,
  ServiceDelivery,
  ServiceDeliveryInput,
  TemporaryPassword,
  UpdateDetectionRuleRequest,
  UpdateServiceRequest,
  UpdateSettingsRequest,
  UpdateUserRequest,
  User,
} from '@/api/generated/model'
import {
  agentRuns,
  allUsers,
  buildHealth,
  buildIncidentOverview,
  buildMetricSeries,
  deploymentById,
  deployments,
  detectionRules,
  environments,
  evidence,
  findings,
  incidentDetail,
  incidentReportMarkdown,
  incidentSummary,
  findUserByEmail,
  loginResponseFor,
  registerMockUser,
  changeMockUser,
  matchesIncident,
  matchesRemediation,
  matchesService,
  METRIC_NAMES,
  project as seededProject,
  remediation,
  remediationDiff,
  remediationPipeline,
  service,
  userFromToken,
  validationRuns,
  verificationFor,
  buildTimeline,
} from './fixtures'
import { mockSettings, resetMockSettings, saveMockSettings } from './settings'

const api = (path: string) => `*/api/v1${path}`

type MetricName = (typeof METRIC_NAMES)[number]

function problem(status: number, title: string, detail?: string, extra?: Record<string, unknown>) {
  return HttpResponse.json(
    {
      type: `https://httpstatuses.com/${status}`,
      title,
      status,
      ...(detail ? { detail } : {}),
      traceId: '00-0000000000000000mock0000000000-0000000000mock00-01',
      ...extra,
    },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  )
}

const notFound = (resource: string) => problem(404, 'Not Found', `${resource} was not found.`)
const bearer = (request: Request) => request.headers.get('Authorization')?.replace(/^Bearer\s+/i, '') ?? null

const timeline = buildTimeline()
/** Alert rules changed through the mock PUT, until the page reloads. */
const savedRules = new Map<string, DetectionRule>()
const currentRules = () => detectionRules.map((rule) => savedRules.get(rule.id) ?? rule)
/** The rollback proposed through the mock POST, if any. */
let mockRollback: Remediation | null = null
/** Projects, services and repositories, changed by the mock writes until the page reloads. */
let projects: ProjectDetail[] = [structuredClone(seededProject)]
/** A hand-closed incident; the recorded events stay as they are. */
let closed = false
const currentState = () => (closed ? 'Closed' : incidentDetail.state)
/** Tests start every case from the fixture. */
export function resetMockWrites() {
  savedRules.clear()
  mockRollback = null
  projects = [structuredClone(seededProject)]
  closed = false
  resetMockSettings()
}

/** A fixed stand-in; the real one is random and shown once. */
const TEMPORARY_PASSWORD = 'mock-temporary-password'
const temporaryPassword = (user: User): TemporaryPassword => ({ user, temporaryPassword: TEMPORARY_PASSWORD })

type EnvironmentInput = CreateServiceRequest['environments'][number]

function withEnvironments(target: Service, inputs: readonly EnvironmentInput[]): Service {
  const environments = [...target.environments]
  for (const input of inputs) {
    const index = environments.findIndex((env) => env.name === input.name)
    if (index >= 0) environments[index] = { ...environments[index], ...input }
    else environments.push({ id: crypto.randomUUID(), serviceId: target.id, ...input })
  }
  return { ...target, environments }
}

const changeProject = (id: string, change: (project: ProjectDetail) => ProjectDetail) => {
  projects = projects.map((project) => (project.id === id ? change(project) : project))
}

/** The fix settings as the API stores them, with its names for what is not set (ServiceDelivery.Missing). */
function withMissing(input: ServiceDeliveryInput): ServiceDelivery {
  const delivery = {
    codePath: input.codePath ?? null,
    patchFolders: input.patchFolders ?? [],
    sandboxImage: input.sandboxImage ?? null,
    databaseConnectionName: input.databaseConnectionName ?? null,
    ciWorkflow: input.ciWorkflow ?? null,
    cdWorkflow: input.cdWorkflow ?? null,
    rollbackWorkflow: input.rollbackWorkflow ?? null,
  }
  const missing = [
    delivery.codePath ? null : 'code folder',
    delivery.patchFolders.length > 0 ? null : 'folders a fix may change',
    delivery.sandboxImage ? null : 'sandbox image',
    delivery.ciWorkflow ? null : 'CI workflow',
    delivery.cdWorkflow ? null : 'deployment workflow',
  ]
  return { ...delivery, missing: missing.filter((name) => name !== null) }
}

/** The rollback as POST /services/{id}/rollback and POST /rollbacks/{id}/approve return it. */
const rollbackDto = ({ id, incidentId, explanation, createdAt, rollback }: Remediation): Rollback => ({
  id,
  serviceId: service.id,
  incidentId,
  ...rollback!,
  reason: explanation,
  createdAt,
})

/** 401 without a known session, 403 for anyone but an Approver (every POST needs Approver). */
function decisionDenied(request: Request) {
  const user = userFromToken(bearer(request))
  if (!user) return problem(401, 'Unauthorized', 'Missing or invalid credentials.')
  if (user.role !== 'Approver') return problem(403, 'Forbidden', 'This needs the Approver role.')
  return null
}

/** The 409 the server returns when the incident is not waiting for this decision. */
function decisionConflict({ needsPassedValidation }: { needsPassedValidation: boolean }) {
  const invalidState = (detail: string) =>
    HttpResponse.json(
      {
        type: 'https://sentinel.dev/problems/invalid-state',
        title: 'Conflict',
        status: 409,
        detail,
        currentState: incidentDetail.state,
        traceId: '00-0000000000000000mock0000000000-0000000000mock00-01',
      },
      { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
    )
  if (incidentDetail.state !== 'AwaitingApproval') {
    return invalidState(`The incident is ${incidentDetail.state}, not AwaitingApproval.`)
  }
  const latest = validationRuns.at(-1)
  if (needsPassedValidation && latest?.outcome !== 'Passed') {
    return invalidState('The latest validation did not pass.')
  }
  return null
}

function approvalFor(decision: Approval['decision'], reason: string | null, request: Request): Approval {
  return {
    id: crypto.randomUUID(),
    remediationId: remediation.id,
    userId: userFromToken(bearer(request))!.id,
    decision,
    reason,
    createdAt: new Date().toISOString(),
  }
}

export const handlers = [
  // --- Auth ------------------------------------------------------------------------------------
  http.post(api('/auth/login'), async ({ request }) => {
    const body = (await request.json().catch(() => null)) as { email?: string; password?: string } | null
    if (!body?.email || !body?.password) {
      return problem(400, 'Validation failed', 'email and password are required', {
        errors: {
          ...(body?.email ? {} : { email: ['required'] }),
          ...(body?.password ? {} : { password: ['required'] }),
        },
      })
    }
    const user = findUserByEmail(body.email)
    if (!user) {
      return problem(401, 'Unauthorized', 'Invalid email or password.')
    }
    if (user.disabled) return problem(403, 'Forbidden', 'This account is turned off. Ask an Approver.')
    return HttpResponse.json(loginResponseFor(user))
  }),

  http.post(api('/auth/register'), async ({ request }) => {
    const body = (await request.json().catch(() => null)) as { name?: string; email?: string; password?: string } | null
    const errors: Record<string, string[]> = {}
    if (!body?.name?.trim()) errors.name = ['required']
    if (!body?.email?.trim()) errors.email = ['required']
    if (!body?.password || body.password.length < 8) errors.password = ['must be at least 8 characters']
    if (Object.keys(errors).length > 0) {
      return problem(400, 'Validation failed', 'Check the highlighted fields.', { errors })
    }
    if (findUserByEmail(body!.email!)) {
      return problem(409, 'Conflict', 'An account with this email already exists.')
    }
    const user = registerMockUser(body!.name!, body!.email!)
    return HttpResponse.json(loginResponseFor(user), { status: 201 })
  }),

  http.get(api('/auth/me'), ({ request }) => {
    const user = userFromToken(bearer(request))
    if (!user) {
      return problem(401, 'Unauthorized', 'Missing or invalid credentials.')
    }
    return HttpResponse.json(user)
  }),

  // Like the mock sign-in, this accepts any current password; "wrong" shows the field error.
  http.post(api('/auth/password'), async ({ request }) => {
    const user = userFromToken(bearer(request))
    if (!user) return problem(401, 'Unauthorized', 'Missing or invalid credentials.')
    const body = (await request.json().catch(() => null)) as { currentPassword?: string; newPassword?: string } | null
    const errors: Record<string, string[]> = {}
    if (!body?.currentPassword) errors.currentPassword = ['required']
    else if (body.currentPassword === 'wrong') errors.currentPassword = ['The current password is wrong.']
    if (!body?.newPassword || body.newPassword.length < 8) errors.newPassword = ['must be at least 8 characters']
    if (Object.keys(errors).length > 0) {
      return problem(400, 'Validation failed', 'Check the highlighted fields.', { errors })
    }
    return HttpResponse.json(loginResponseFor(changeMockUser(user.id, { mustChangePassword: false })!))
  }),

  // --- Users (Approver only, reads included) ---------------------------------------------------
  http.get(api('/users'), ({ request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const url = new URL(request.url)
    const page = Number(url.searchParams.get('page') ?? '1')
    const pageSize = Number(url.searchParams.get('pageSize') ?? '20')
    const all = allUsers()
    const body: PagedUser = { items: all.slice((page - 1) * pageSize, page * pageSize), page, pageSize, total: all.length }
    return HttpResponse.json(body)
  }),
  http.patch(api('/users/:id'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const id = String(params.id)
    if (userFromToken(bearer(request))?.id === id) {
      return problem(409, 'Conflict', 'You cannot change your own account; ask another Approver.')
    }
    const user = changeMockUser(id, (await request.json()) as UpdateUserRequest)
    return user ? HttpResponse.json(user) : notFound(`User '${id}'`)
  }),
  http.post(api('/users'), async ({ request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const { name, email, role } = (await request.json()) as CreateUserRequest
    if (findUserByEmail(email)) return problem(409, 'Conflict', 'An account with this e-mail already exists.')
    return HttpResponse.json(temporaryPassword(registerMockUser(name, email, { role, mustChangePassword: true })), { status: 201 })
  }),
  http.post(api('/users/:id/reset-password'), ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const id = String(params.id)
    if (userFromToken(bearer(request))?.id === id) {
      return problem(409, 'Conflict', 'Change your own password on the password page.')
    }
    const user = changeMockUser(id, { mustChangePassword: true })
    return user ? HttpResponse.json(temporaryPassword(user)) : notFound(`User '${id}'`)
  }),

  // --- Settings (Approver only, reads included) -------------------------------------------------
  http.get(api('/settings'), ({ request }) => {
    const denied = decisionDenied(request)
    return denied ?? HttpResponse.json(mockSettings(userFromToken(bearer(request))!.name))
  }),
  http.patch(api('/settings'), async ({ request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const errors = saveMockSettings(((await request.json()) as UpdateSettingsRequest).changes)
    if (errors) return problem(400, 'One or more validation errors occurred.', undefined, { errors })
    return HttpResponse.json(mockSettings(userFromToken(bearer(request))!.name))
  }),

  // --- Projects, services and repositories -----------------------------------------------------
  http.get(api('/projects'), ({ request }) => {
    const url = new URL(request.url)
    const page = Number(url.searchParams.get('page') ?? '1')
    const pageSize = Number(url.searchParams.get('pageSize') ?? '20')
    const items = projects.map(({ id, name, createdAt }) => ({ id, name, createdAt }))
    const body: PagedProject = { items: items.slice((page - 1) * pageSize, page * pageSize), page, pageSize, total: items.length }
    return HttpResponse.json(body)
  }),
  http.post(api('/projects'), async ({ request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const { name } = (await request.json()) as { name: string }
    const created = { id: crypto.randomUUID(), name, createdAt: new Date().toISOString() }
    projects = [...projects, { ...created, services: [], repositories: [] }]
    return HttpResponse.json(created, { status: 201 })
  }),
  http.get(api('/projects/:id'), ({ params }) => {
    const found = projects.find((project) => project.id === params.id)
    return found ? HttpResponse.json(found) : notFound(`Project '${params.id}'`)
  }),
  http.post(api('/projects/:id/services'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const id = String(params.id)
    if (!projects.some((project) => project.id === id)) return notFound(`Project '${id}'`)
    const { name, language, repositoryId, environments: inputs, delivery } = (await request.json()) as CreateServiceRequest
    if (projects.some((project) => project.services.some((existing) => existing.name === name))) {
      return problem(409, 'Conflict', `A service named ${name} already exists.`)
    }
    const created = withEnvironments(
      {
        id: crypto.randomUUID(),
        projectId: id,
        name,
        language,
        createdAt: new Date().toISOString(),
        repositoryId: repositoryId ?? null,
        environments: [],
        delivery: withMissing(delivery ?? {}),
      },
      inputs,
    )
    changeProject(id, (project) => ({ ...project, services: [...project.services, created] }))
    return HttpResponse.json(created, { status: 201 })
  }),
  http.patch(api('/services/:id'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const found = projects.flatMap((project) => project.services).find((existing) => existing.id === params.id)
    if (!found) return notFound(`Service '${params.id}'`)
    const { environments: inputs, delivery, ...change } = (await request.json()) as UpdateServiceRequest
    const saved = withEnvironments(
      { ...found, ...change, delivery: delivery ? withMissing(delivery) : found.delivery },
      inputs ?? [],
    )
    changeProject(found.projectId, (project) => ({
      ...project,
      services: project.services.map((existing) => (existing.id === saved.id ? saved : existing)),
    }))
    return HttpResponse.json(saved)
  }),
  http.post(api('/projects/:id/repositories'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const found = projects.find((project) => project.id === params.id)
    if (!found) return notFound(`Project '${params.id}'`)
    const { owner, name, defaultBranch, installationId } = (await request.json()) as ConnectRepositoryRequest
    if (found.repositories.some((existing) => existing.owner === owner && existing.name === name)) {
      return problem(409, 'Conflict', `${owner}/${name} is already connected.`)
    }
    const created = {
      id: crypto.randomUUID(),
      projectId: found.id,
      provider: 'github',
      owner,
      name,
      defaultBranch: defaultBranch ?? 'main',
      installationId: installationId ?? null,
    }
    changeProject(found.id, (project) => ({ ...project, repositories: [...project.repositories, created] }))
    return HttpResponse.json(created, { status: 201 })
  }),
  http.delete(api('/repositories/:id'), ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const found = projects.find((project) => project.repositories.some((existing) => existing.id === params.id))
    if (!found) return notFound(`Repository '${params.id}'`)
    changeProject(found.id, (project) => ({
      ...project,
      repositories: project.repositories.filter((existing) => existing.id !== params.id),
      services: project.services.map((existing) =>
        existing.repositoryId === params.id ? { ...existing, repositoryId: null } : existing,
      ),
    }))
    return new HttpResponse(null, { status: 204 })
  }),

  // --- Incidents -------------------------------------------------------------------------------
  // The fixture has one incident and its recorded events, so a reported incident opens that one.
  http.post(api('/incidents'), async ({ request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const body = (await request.json().catch(() => null)) as Partial<CreateIncidentRequest> | null
    if (!body?.title?.trim()) {
      return problem(400, 'Validation failed', 'Check the highlighted fields.', { errors: { title: ['required'] } })
    }
    if (!body.serviceId || !matchesService(body.serviceId)) return notFound(`Service '${body.serviceId}'`)
    return HttpResponse.json(incidentDetail, { status: 201 })
  }),
  http.get(api('/incidents'), ({ request }) => {
    const url = new URL(request.url)
    const statuses = url.searchParams.getAll('status')
    const severity = url.searchParams.get('severity')
    const serviceId = url.searchParams.get('serviceId')
    const q = url.searchParams.get('q')?.trim().toLowerCase()
    const page = Number(url.searchParams.get('page') ?? '1')
    const pageSize = Number(url.searchParams.get('pageSize') ?? '20')

    if (!Number.isInteger(page) || page < 1) {
      return problem(400, 'Validation failed', 'page must be an integer >= 1', { errors: { page: ['invalid'] } })
    }
    if (!Number.isInteger(pageSize) || pageSize < 1 || pageSize > 100) {
      return problem(400, 'Validation failed', 'pageSize must be between 1 and 100', {
        errors: { pageSize: ['invalid'] },
      })
    }

    let items = [{ ...incidentSummary, state: currentState() }]
    if (statuses.length > 0 && !statuses.includes(currentState())) items = []
    if (serviceId && serviceId !== incidentSummary.serviceId) items = []
    const text = [incidentSummary.key, incidentSummary.title, incidentSummary.serviceName]
    if (q && !text.some((value) => value.toLowerCase().includes(q))) items = []
    if (severity && severity !== incidentSummary.severity) items = []

    const total = items.length
    const start = (page - 1) * pageSize
    const body: PagedIncidentSummary = { items: items.slice(start, start + pageSize), page, pageSize, total }
    return HttpResponse.json(body)
  }),

  // Before /incidents/:id, which would match it too.
  http.get(api('/incidents/overview'), () =>
    HttpResponse.json(buildIncidentOverview([{ ...incidentSummary, state: currentState() }])),
  ),
  http.get(api('/incidents/:id'), ({ params }) => {
    if (!matchesIncident(String(params.id))) return notFound(`Incident '${params.id}'`)
    return HttpResponse.json({ ...incidentDetail, state: currentState() })
  }),
  http.post(api('/incidents/:id/close'), ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    if (!matchesIncident(String(params.id))) return notFound(`Incident '${params.id}'`)
    if (closed) return problem(409, 'Conflict', 'The incident is Closed.')
    closed = true
    return HttpResponse.json({ ...incidentDetail, state: currentState() })
  }),

  http.get(api('/incidents/:id/timeline'), ({ params, request }) => {
    if (!matchesIncident(String(params.id))) return notFound(`Incident '${params.id}'`)
    const after = Number(new URL(request.url).searchParams.get('afterSequence') ?? '0')
    if (!Number.isInteger(after) || after < 0) {
      return problem(400, 'Validation failed', 'afterSequence must be an integer >= 0')
    }
    return HttpResponse.json(timeline.filter((e) => e.sequence > after))
  }),

  http.get(api('/incidents/:id/evidence'), ({ params }) =>
    matchesIncident(String(params.id)) ? HttpResponse.json(evidence) : notFound(`Incident '${params.id}'`),
  ),
  http.get(api('/incidents/:id/findings'), ({ params }) =>
    matchesIncident(String(params.id)) ? HttpResponse.json(findings) : notFound(`Incident '${params.id}'`),
  ),
  http.get(api('/incidents/:id/agents'), ({ params }) =>
    matchesIncident(String(params.id)) ? HttpResponse.json(agentRuns) : notFound(`Incident '${params.id}'`),
  ),
  http.get(api('/incidents/:id/remediations'), ({ params }) =>
    matchesIncident(String(params.id)) ? HttpResponse.json([remediation, ...(mockRollback ? [mockRollback] : [])]) : notFound(`Incident '${params.id}'`),
  ),
  http.get(api('/incidents/:id/report'), ({ params }) => {
    if (!matchesIncident(String(params.id))) return notFound(`Incident '${params.id}'`)
    return new HttpResponse(incidentReportMarkdown, {
      status: 200,
      headers: { 'Content-Type': 'text/markdown' },
    })
  }),

  // --- Remediations ----------------------------------------------------------------------------
  http.get(api('/remediations/:id'), ({ params }) =>
    matchesRemediation(String(params.id)) ? HttpResponse.json(remediation) : notFound(`Remediation '${params.id}'`),
  ),
  http.get(api('/remediations/:id/diff'), ({ params }) => {
    if (!matchesRemediation(String(params.id))) return notFound(`Remediation '${params.id}'`)
    return new HttpResponse(remediationDiff, { status: 200, headers: { 'Content-Type': 'text/x-diff' } })
  }),
  http.get(api('/remediations/:id/validation'), ({ params }) =>
    matchesRemediation(String(params.id)) ? HttpResponse.json(validationRuns) : notFound(`Remediation '${params.id}'`),
  ),
  // Decisions follow the server's guards (docs/components/api.md, PL-18). The fixture incident is
  // finished (Resolved), so against the plain mocks both answer 409, as the real API would.
  http.post(api('/remediations/:id/approve'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    if (!matchesRemediation(String(params.id))) return notFound(`Remediation '${params.id}'`)
    const blocked = decisionConflict({ needsPassedValidation: true })
    if (blocked) return blocked
    const body = (await request.json().catch(() => null)) as { comment?: string | null } | null
    return HttpResponse.json(approvalFor('Approved', body?.comment?.trim() || null, request))
  }),
  http.post(api('/remediations/:id/reject'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    if (!matchesRemediation(String(params.id))) return notFound(`Remediation '${params.id}'`)
    const body = (await request.json().catch(() => null)) as { reason?: unknown } | null
    const reason = typeof body?.reason === 'string' ? body.reason.trim() : ''
    if (reason.length < 10) {
      return problem(400, 'Validation failed', 'reason must be at least 10 characters.', {
        errors: { reason: ['Give a reason of at least 10 characters.'] },
      })
    }
    const blocked = decisionConflict({ needsPassedValidation: false })
    if (blocked) return blocked
    return HttpResponse.json(approvalFor('Rejected', reason, request))
  }),
  http.get(api('/remediations/:id/pipeline'), ({ params }) =>
    matchesRemediation(String(params.id))
      ? HttpResponse.json(remediationPipeline)
      : notFound(`Remediation '${params.id}'`),
  ),

  // --- Services, environments, deployments -----------------------------------------------------
  http.get(api('/environments'), () => HttpResponse.json(environments)),

  http.get(api('/services/:id/health'), ({ params, request }) => {
    if (!matchesService(String(params.id))) return notFound(`Service '${params.id}'`)
    const environment = new URL(request.url).searchParams.get('environment') ?? 'production'
    return HttpResponse.json(buildHealth(environment))
  }),

  http.get(api('/services/:id/metrics'), ({ params, request }) => {
    if (!matchesService(String(params.id))) return notFound(`Service '${params.id}'`)
    const url = new URL(request.url)
    const name = url.searchParams.get('name')
    if (!name || !METRIC_NAMES.includes(name as MetricName)) {
      return problem(400, 'Validation failed', `name must be one of: ${METRIC_NAMES.join(', ')}`, {
        errors: { name: ['invalid'] },
      })
    }
    return HttpResponse.json(
      buildMetricSeries(name as MetricName, url.searchParams.get('from') ?? undefined, url.searchParams.get('to') ?? undefined),
    )
  }),

  http.get(api('/services/:id/detection-rules'), ({ params }) =>
    matchesService(String(params.id)) ? HttpResponse.json(currentRules()) : notFound(`Service '${params.id}'`),
  ),
  http.put(api('/services/:id/detection-rules/:ruleId'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const rule = matchesService(String(params.id)) ? currentRules().find((r) => r.id === params.ruleId) : undefined
    if (!rule) return notFound(`Detection rule '${params.ruleId}'`)
    const saved = { ...rule, ...((await request.json()) as UpdateDetectionRuleRequest) }
    savedRules.set(rule.id, saved)
    return HttpResponse.json(saved)
  }),

  http.get(api('/services/:id/deployments'), ({ params, request }) => {
    if (!matchesService(String(params.id))) return notFound(`Service '${params.id}'`)
    const environment = new URL(request.url).searchParams.get('environment')
    const items = environment ? deployments.filter((d) => d.environment === environment) : deployments
    return HttpResponse.json(items)
  }),

  http.get(api('/services/:id'), ({ params }) =>
    matchesService(String(params.id)) ? HttpResponse.json(service) : notFound(`Service '${params.id}'`),
  ),

  http.get(api('/deployments/:id/verification'), ({ params }) => {
    const verification = verificationFor(String(params.id))
    return verification ? HttpResponse.json(verification) : notFound(`Deployment '${params.id}'`)
  }),

  http.get(api('/deployments/:id'), ({ params }) => {
    const deployment = deploymentById(String(params.id))
    return deployment ? HttpResponse.json(deployment) : notFound(`Deployment '${params.id}'`)
  }),

  // The target rule is the API's: the newest other version that passed its recovery check. The fixture
  // itself has no rollback (it is the happy path), so there is none to approve until one is proposed.
  http.post(api('/services/:id/rollback'), async ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    if (!matchesService(String(params.id))) return notFound(`Service '${params.id}'`)
    const { environment, targetVersion, reason } = (await request.json()) as RollbackRequest
    const current = environments.find((env) => env.name === environment)?.currentVersion
    const target = deployments
      .filter((d) => d.environment === environment && d.version !== current && verificationFor(d.id)?.result === 'Passed')
      .filter((d) => !targetVersion || d.version === targetVersion)
      .sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt))[0]
    if (!target) {
      return problem(
        409,
        'Conflict',
        targetVersion
          ? `Version ${targetVersion} has no Passed verification in ${environment}, or it is the current version.`
          : `No verified version to roll back to in ${environment} (current ${current ?? 'none'}).`,
      )
    }
    mockRollback = {
      ...remediation,
      id: crypto.randomUUID(),
      kind: 'Rollback',
      status: 'Proposed',
      branchName: null,
      explanation: reason,
      risks: `Rolls ${environment} back from ${current ?? 'unknown'} to ${target.version} (${target.imageTag}), the newest verified release.`,
      filesChanged: [],
      linesChanged: 0,
      createdAt: new Date().toISOString(),
      rollback: { environment, targetVersion: target.version, targetImageTag: target.imageTag, status: 'Proposed' },
    }
    return HttpResponse.json(rollbackDto(mockRollback), { status: 201 })
  }),
  http.post(api('/rollbacks/:id/approve'), ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const proposal = mockRollback
    if (!proposal || proposal.id !== params.id) return notFound(`Rollback '${params.id}'`)
    if (proposal.status !== 'Proposed') {
      return problem(409, 'Conflict', `The rollback is ${proposal.status}, not Proposed.`)
    }
    const approved: Remediation = { ...proposal, status: 'Approved', rollback: { ...proposal.rollback!, status: 'Approved' } }
    mockRollback = approved
    return HttpResponse.json(rollbackDto(approved), { status: 202 })
  }),
  http.post(api('/rollbacks/:id/reject'), ({ params, request }) => {
    const denied = decisionDenied(request)
    if (denied) return denied
    const proposal = mockRollback
    if (!proposal || proposal.id !== params.id) return notFound(`Rollback '${params.id}'`)
    if (proposal.status !== 'Proposed') {
      return problem(409, 'Conflict', `The rollback is ${proposal.status}, not Proposed.`)
    }
    const rejected: Remediation = { ...proposal, status: 'Rejected', rollback: { ...proposal.rollback!, status: 'Rejected' } }
    mockRollback = rejected
    return HttpResponse.json(rollbackDto(rejected))
  }),
]
