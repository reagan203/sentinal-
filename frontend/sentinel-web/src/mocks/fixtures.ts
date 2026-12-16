/**
 * Fixture-backed response data for the MSW REST handlers (UI-03.3A).
 *
 * Raw inputs come from fixtures/inc-1042 (the shared golden fixture; never modified here).
 * They are reshaped into the OpenAPI response DTOs — field names come from the contract
 * (generated types in @/api/generated/model), values from the fixtures / expected.json /
 * the recorded event stream. No response fields are invented and no DTO interfaces are
 * duplicated; the generated types drive the shapes.
 *
 * Fixtures are imported as modules (not read from disk) so this works identically in the
 * browser worker (dev) and the Node server (Vitest).
 */
import type {
  AgentRun,
  Deployment,
  DetectionRule,
  EnvironmentStatus,
  Evidence,
  Finding,
  IncidentDetail,
  IncidentEvent,
  IncidentOverview,
  IncidentSummary,
  LoginResponse,
  MetricPoint,
  MetricSeries,
  ProjectDetail,
  Remediation,
  RemediationPipeline,
  Service,
  ServiceHealth,
  User,
  ValidationRun,
  Verification,
} from '@/api/generated/model'

import { loadReplay, rawReplayEvents, REPLAY_STARTED_AT, type RawReplayEvent } from '@/realtime/replay'
import deploymentsFixture from '../../../../fixtures/inc-1042/deployments.json'
import metricsFixture from '../../../../fixtures/inc-1042/telemetry/metrics.json'
import expected from '../../../../fixtures/inc-1042/expected.json'
import diffText from '../../../../fixtures/inc-1042/repo/expected-fix.diff?raw'

// --- Seed identifiers (docs/components/api.md §Seed; must match the contract examples) ---------
export const IDS = {
  project: '5e6d0a2b-0000-4000-8000-000000000001',
  service: '5e6d0a2b-0000-4000-8000-000000000101',
  envStaging: '5e6d0a2b-0000-4000-8000-000000000201',
  envProduction: '5e6d0a2b-0000-4000-8000-000000000202',
  repository: '5e6d0a2b-0000-4000-8000-000000000301',
  incident: '7b1e3c0a-4d2f-4a8e-9b61-2f0c8d1e1042',
} as const

export const INCIDENT_KEY = 'INC-1042'
const SERVICE_NAME = 'payments-api'
const STARTED_AT = REPLAY_STARTED_AT
const RESOLVED_AT = '2026-11-28T14:52:40Z'

// --- Users (docs/components/auth.md) -----------------------------------------------------------
export const approver: User = {
  id: '15e00000-0000-4000-8000-000000000001',
  name: 'Asha Approver',
  email: 'approver@acme.test',
  role: 'Approver',
  disabled: false,
  mustChangePassword: false,
}
export const viewer: User = {
  id: '15e00000-0000-4000-8000-000000000002',
  name: 'Victor Viewer',
  email: 'viewer@acme.test',
  role: 'Viewer',
  disabled: false,
  mustChangePassword: false,
}
export const users: readonly User[] = [approver, viewer]

/** Accounts created through the mock sign-up or POST /users. Lives until reload or reset. */
const registeredUsers: User[] = []

export function findUserByEmail(email: string): User | undefined {
  const wanted = email.trim().toLowerCase()
  return allUsers().find((u) => u.email.toLowerCase() === wanted)
}

/** Sign-up always makes a Viewer; an Approver can create any role, with a temporary password. */
export function registerMockUser(name: string, email: string, created: Partial<User> = {}): User {
  const user: User = {
    id: crypto.randomUUID(),
    name: name.trim(),
    email: email.trim(),
    role: 'Viewer',
    disabled: false,
    mustChangePassword: false,
    ...created,
  }
  registeredUsers.push(user)
  return user
}

/** Accounts changed through the mocks (role, access, password). Lives until reload or reset. */
const changedUsers = new Map<string, Partial<User>>()

export function resetRegisteredUsers(): void {
  registeredUsers.length = 0
  changedUsers.clear()
}

export function allUsers(): User[] {
  return [...users, ...registeredUsers]
    .map((user) => ({ ...user, ...changedUsers.get(user.id) }))
    .sort((a, b) => a.name.localeCompare(b.name))
}

export function changeMockUser(id: string, change: Partial<User>): User | undefined {
  if (!allUsers().some((user) => user.id === id)) return undefined
  changedUsers.set(id, { ...changedUsers.get(id), ...change })
  return allUsers().find((user) => user.id === id)
}

/** Mock bearer token encoding the role; parsed back by the /auth/me handler. */
export function mockTokenFor(user: User): string {
  return `mock-jwt.${user.role}.${user.id}`
}
export function userFromToken(token: string | null): User | undefined {
  if (!token) return undefined
  const id = token.split('.')[2]
  return allUsers().find((u) => u.id === id)
}

export function loginResponseFor(user: User): LoginResponse {
  // Issued now with the documented 8 h lifetime (docs/components/auth.md). Basing it on the
  // replay start would put it in the past, so every mock sign-in would be expired at once.
  const expiresAt = new Date(Date.now() + 8 * 60 * 60 * 1000).toISOString()
  return { accessToken: mockTokenFor(user), expiresAt, user }
}

// --- Event stream helpers ----------------------------------------------------------------------
const rawEvents = rawReplayEvents('happy')

/**
 * The persisted timeline: full IncidentEvent envelopes for the 64 recorded events. Uses the same
 * synthesis as the fake stream, so recovered events are identical to the live ones.
 */
export function buildTimeline(): IncidentEvent[] {
  return loadReplay('happy').map((item) => item.envelope)
}

const timeline = buildTimeline()
function occurredAtOf(predicate: (e: RawReplayEvent) => boolean): string {
  const index = rawEvents.findIndex(predicate)
  return index >= 0 ? timeline[index].occurredAt : STARTED_AT
}
function eventsOfType(type: string): Array<{ raw: RawReplayEvent; occurredAt: string }> {
  return rawEvents
    .map((raw, index) => ({ raw, occurredAt: timeline[index].occurredAt }))
    .filter((e) => e.raw.type === type)
}

// --- Incident ----------------------------------------------------------------------------------
const evidenceEvents = eventsOfType('EvidenceCollected')
const findingEvents = eventsOfType('FindingCreated')

export const incidentDetail: IncidentDetail = {
  id: IDS.incident,
  key: INCIDENT_KEY,
  serviceId: IDS.service,
  serviceName: SERVICE_NAME,
  title: 'payments-api error rate 42.8% in production',
  severity: 'Critical',
  state: 'Resolved',
  fingerprint: 'payments-api:ErrorRate',
  startedAt: STARTED_AT,
  resolvedAt: RESOLVED_AT,
  lastSequence: timeline.length,
  workflowVersion: 1,
  evidenceCount: evidenceEvents.length,
  findingCount: findingEvents.length,
}

export const incidentSummary: IncidentSummary = {
  id: incidentDetail.id,
  key: incidentDetail.key,
  serviceId: incidentDetail.serviceId,
  serviceName: incidentDetail.serviceName,
  title: incidentDetail.title,
  severity: incidentDetail.severity,
  state: incidentDetail.state,
  startedAt: incidentDetail.startedAt,
  resolvedAt: incidentDetail.resolvedAt,
}

/** What GET /incidents/overview answers for these incidents: a count per state and severity, and the newest five. */
export function buildIncidentOverview(incidents: readonly IncidentSummary[]): IncidentOverview {
  const groups = new Map<string, IncidentOverview['counts'][number]>()
  for (const { state, severity } of incidents) {
    const key = `${state}/${severity}`
    groups.set(key, { state, severity, count: (groups.get(key)?.count ?? 0) + 1 })
  }
  const newest = [...incidents].sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt))
  return { counts: [...groups.values()], recent: newest.slice(0, 5) }
}

/** Matches an incident path param against the incident's UUID or its key (case-insensitive). */
export function matchesIncident(idOrKey: string): boolean {
  return idOrKey === IDS.incident || idOrKey.toUpperCase() === INCIDENT_KEY
}

// --- Evidence / findings / agents --------------------------------------------------------------
export const evidence: Evidence[] = evidenceEvents.map(({ raw, occurredAt }) => {
  const p = raw.payload
  return {
    id: p.evidenceId as string,
    incidentId: IDS.incident,
    type: p.type as Evidence['type'],
    source: p.source as string,
    toolCallId: `toolu_${String(p.evidenceId).slice(0, 8)}`,
    content: { summary: p.summary as string },
    observedAt: occurredAt,
  }
})

export const findings: Finding[] = findingEvents.map(({ raw }) => {
  const p = raw.payload
  return {
    id: p.findingId as string,
    incidentId: IDS.incident,
    agentRunId: null,
    kind: p.kind as Finding['kind'],
    description: p.summary as string,
    confidence: p.confidence as number,
    disproof: null,
    evidenceIds: (p.evidenceIds as string[]) ?? [],
  }
})

const investigationId = (rawEvents.find((e) => e.type === 'InvestigationStarted')?.payload
  .investigationId as string | undefined) ?? '00000100-0000-4000-8000-000000000100'

export const agentRuns: AgentRun[] = eventsOfType('AgentCompleted').map(({ raw }) => {
  const p = raw.payload
  const tokens = (p.tokens as number) ?? 0
  const startedAt = occurredAtOf((e) => e.type === 'AgentStarted' && e.payload.agentRunId === p.agentRunId)
  return {
    id: p.agentRunId as string,
    investigationId,
    agent: p.agent as string,
    status: (p.succeeded as boolean) ? 'Succeeded' : 'Failed',
    model: 'claude-sonnet-4',
    inputTokens: Math.round(tokens * 0.7),
    outputTokens: tokens - Math.round(tokens * 0.7),
    durationMs: (p.durationMs as number) ?? 0,
    startedAt,
  }
})

// --- Remediation + pipeline --------------------------------------------------------------------
const remediationEvent = rawEvents.find((e) => e.type === 'RemediationGenerated')
export const REMEDIATION_ID = (remediationEvent?.payload.remediationId as string | undefined)
  ?? '00000300-0000-4000-8000-000000000300'

export const remediation: Remediation = {
  id: REMEDIATION_ID,
  incidentId: IDS.incident,
  kind: 'CodePatch',
  branchName: 'sentinel/fix-INC-1042',
  explanation: `Dispose the connection with \`await using\` so it returns to the pool: ${expected.fix}`,
  risks: 'Low; behaviour unchanged except connection lifetime.',
  attempt: 1,
  status: 'Validated',
  filesChanged: (remediationEvent?.payload.filesChanged as string[]) ?? [expected.file],
  linesChanged: (remediationEvent?.payload.linesChanged as number) ?? 31,
  createdAt: occurredAtOf((e) => e.type === 'RemediationGenerated'),
}

export function matchesRemediation(id: string): boolean {
  return id === REMEDIATION_ID
}

export const remediationDiff: string = diffText

const validationEvent = rawEvents.find((e) => e.type === 'ValidationCompleted')
export const validationRuns: ValidationRun[] = validationEvent
  ? [
      {
        id: validationEvent.payload.validationRunId as string,
        remediationId: REMEDIATION_ID,
        outcome: validationEvent.payload.outcome as ValidationRun['outcome'],
        passed: validationEvent.payload.passed as number,
        failed: validationEvent.payload.failed as number,
        report: { passed: validationEvent.payload.passed, failed: validationEvent.payload.failed },
        logs: 'Sandbox run completed. 48 passed, 0 failed.',
        durationMs: validationEvent.payload.durationMs as number,
        executedAt: occurredAtOf((e) => e.type === 'ValidationCompleted'),
      },
    ]
  : []

const prEvent = rawEvents.find((e) => e.type === 'PullRequestOpened')
export const remediationPipeline: RemediationPipeline = {
  remediationId: REMEDIATION_ID,
  pullRequest: prEvent
    ? {
        number: prEvent.payload.number as number,
        url: prEvent.payload.url as string,
        branch: prEvent.payload.branch as string,
        headSha: 'b7e1c02',
      }
    : null,
  runs: [
    {
      id: '00000600-0000-4000-8000-000000000600',
      externalRunId: 1188233,
      workflow: 'ci.yml',
      job: 'build',
      status: 'Completed',
      conclusion: 'Success',
      url: 'https://github.com/example-org/sentinel-demo/actions/runs/1188233',
      startedAt: occurredAtOf((e) => e.type === 'IncidentStateChanged' && e.payload.to === 'CIRunning'),
      completedAt: occurredAtOf((e) => e.type === 'IncidentStateChanged' && e.payload.to === 'DeployingStaging'),
    },
    {
      id: '00000601-0000-4000-8000-000000000601',
      externalRunId: 1188234,
      workflow: 'cd.yml',
      job: 'deploy-staging',
      status: 'Completed',
      conclusion: 'Success',
      url: 'https://github.com/example-org/sentinel-demo/actions/runs/1188234',
      startedAt: occurredAtOf((e) => e.type === 'IncidentStateChanged' && e.payload.to === 'DeployingStaging'),
      completedAt: occurredAtOf((e) => e.type === 'IncidentStateChanged' && e.payload.to === 'Resolved'),
    },
  ],
}

// --- Incident report (text/markdown) -----------------------------------------------------------
export const incidentReportMarkdown = `# Incident ${INCIDENT_KEY} — ${incidentDetail.title}

- **Service:** ${SERVICE_NAME} (production)
- **Severity:** ${incidentDetail.severity}
- **Started:** ${STARTED_AT}
- **Resolved:** ${RESOLVED_AT}

## Root cause

${expected.rootCause}

- **File:** \`${expected.file}\`
- **Method:** \`${expected.method}\` (lines ${expected.lineRange[0]}–${expected.lineRange[1]})
- **Introduced in:** \`${expected.commit}\` (version ${expected.deployedVersion})

## Fix

\`\`\`csharp
${expected.fix}
\`\`\`

Deployed as version 1.4.3; recovery verified (error rate 42.8% → 0.4%).
`

// --- Service, environments, metrics, health ----------------------------------------------------
export const service: Service = {
  id: IDS.service,
  projectId: IDS.project,
  name: SERVICE_NAME,
  language: 'C#',
  createdAt: '2026-11-28T09:00:00Z',
  repositoryId: null,
  environments: [
    { id: IDS.envStaging, serviceId: IDS.service, name: 'staging', baseUrl: 'http://localhost:5101', requiresApproval: false },
    { id: IDS.envProduction, serviceId: IDS.service, name: 'production', baseUrl: 'http://localhost:5201', requiresApproval: true },
  ],
  delivery: {
    codePath: 'demo/PaymentsApi',
    patchFolders: ['src', 'tests'],
    sandboxImage: 'sentinel-sandbox-payments:current',
    databaseConnectionName: 'Payments',
    ciWorkflow: 'payments-ci',
    cdWorkflow: 'payments-cd',
    rollbackWorkflow: 'rollback.yml',
    missing: [],
  },
}

/** The seeded project (docs/components/api.md §Seed). The repository's owner is the contract's example. */
export const project: ProjectDetail = {
  id: IDS.project,
  name: 'Acme Payments',
  createdAt: '2026-11-28T09:00:00Z',
  services: [service],
  repositories: [
    {
      id: IDS.repository,
      projectId: IDS.project,
      provider: 'github',
      owner: 'acme',
      name: 'sentinel-demo',
      defaultBranch: 'main',
      installationId: null,
    },
  ],
}

/**
 * The DetectionRule example from contracts/openapi.yaml. It agrees with the fixture's
 * IncidentDetected event: "ErrorRate > 10% (2 windows)".
 */
export const detectionRules: DetectionRule[] = [
  {
    id: 'de7ec700-0000-4000-8000-000000000001',
    serviceId: IDS.service,
    kind: 'ErrorRate',
    threshold: 0.1,
    minRequests: 100,
    windows: 2,
    enabled: true,
  },
  {
    id: 'de7ec700-0000-4000-8000-000000000002',
    serviceId: IDS.service,
    kind: 'LatencyP95',
    threshold: 2000,
    minRequests: 0,
    windows: 2,
    enabled: true,
  },
  {
    id: 'de7ec700-0000-4000-8000-000000000003',
    serviceId: IDS.service,
    kind: 'PoolUsage',
    threshold: 0.9,
    minRequests: 0,
    windows: 2,
    enabled: true,
  },
]

type MetricName =
  | 'error_rate'
  | 'request_rate'
  | 'request_count'
  | 'p95_latency_ms'
  | 'pool_in_use'
  | 'pool_max'
  | 'pool_usage_pct'
  | 'traffic_absent'

const metricSeries = metricsFixture.series as Record<MetricName, Array<{ timestamp: string; value: number }>>

function latestValue(name: MetricName): number {
  const points = metricSeries[name]
  return points.length > 0 ? points[points.length - 1].value : 0
}

export function buildMetricSeries(name: MetricName, from?: string, to?: string): MetricSeries {
  const points: MetricPoint[] = metricSeries[name].map((p) => ({
    timestamp: p.timestamp,
    value: p.value,
    labels: { environment: 'production' },
  }))
  const filtered = points.filter((p) => {
    const t = Date.parse(p.timestamp)
    if (from && t < Date.parse(from)) return false
    if (to && t > Date.parse(to)) return false
    return true
  })
  return {
    serviceId: IDS.service,
    name,
    from: from ?? metricsFixture.from,
    to: to ?? metricsFixture.to,
    simulated: true,
    points: filtered,
  }
}

export const METRIC_NAMES: readonly MetricName[] = [
  'error_rate',
  'request_rate',
  'request_count',
  'p95_latency_ms',
  'pool_in_use',
  'pool_max',
  'pool_usage_pct',
  'traffic_absent',
]

export function buildHealth(environment: string): ServiceHealth {
  const errorRate = latestValue('error_rate')
  const p95Ms = latestValue('p95_latency_ms')
  const poolPct = latestValue('pool_usage_pct')
  const requestRate = latestValue('request_rate')
  const status: ServiceHealth['status'] =
    errorRate > 0.1 || p95Ms > 2000 || poolPct > 90
      ? 'Critical'
      : errorRate < 0.01 && poolPct < 70
        ? 'Healthy'
        : 'Degraded'
  return {
    serviceId: IDS.service,
    environment,
    errorRate,
    p95Ms,
    poolPct,
    requestRate,
    status,
    simulated: true,
    observedAt: metricsFixture.to,
  }
}

// --- Deployments + verification ----------------------------------------------------------------
interface RawDeployment {
  id: string
  service: string
  environment: string
  version: string
  commitSha: string
  imageTag: string
  type: string
  status: string
  verification: string
  triggeredBy: string
  startedAt: string
  finishedAt: string | null
}
const rawDeployments = deploymentsFixture as RawDeployment[]

export const deployments: Deployment[] = rawDeployments.map((d) => ({
  id: d.id,
  serviceId: IDS.service,
  environmentId: d.environment === 'production' ? IDS.envProduction : IDS.envStaging,
  environment: d.environment,
  version: d.version,
  commitSha: d.commitSha,
  imageTag: d.imageTag,
  type: d.type as Deployment['type'],
  status: d.status as Deployment['status'],
  triggeredBy: d.triggeredBy,
  startedAt: d.startedAt,
  finishedAt: d.finishedAt,
}))

export function deploymentById(id: string): Deployment | undefined {
  return deployments.find((d) => d.id === id)
}

export function verificationFor(deploymentId: string): Verification | undefined {
  const raw = rawDeployments.find((d) => d.id === deploymentId)
  if (!raw) return undefined
  const passed = raw.verification === 'Passed'
  return {
    deploymentId,
    result: raw.verification as Verification['result'],
    baseline: { errorRate: 0.428, p95Ms: 3120, poolPct: 100, requests: 1200 },
    post: passed
      ? { errorRate: 0.004, p95Ms: 180, poolPct: 22, requests: 1200 }
      : { errorRate: 0.428, p95Ms: 3120, poolPct: 100, requests: 1200 },
    reason: passed ? 'error rate -42.4 pts' : 'post-deploy window not yet elapsed',
    checkedAt: metricsFixture.to,
  }
}

export const environments: EnvironmentStatus[] = [
  {
    id: IDS.envStaging,
    serviceId: IDS.service,
    serviceName: SERVICE_NAME,
    name: 'staging',
    baseUrl: 'http://localhost:5101',
    requiresApproval: false,
    currentVersion: '1.4.3',
    currentCommitSha: 'b7e1c02',
    lastDeployedAt: '2026-11-28T14:45:00Z',
    health: 'Healthy',
  },
  {
    id: IDS.envProduction,
    serviceId: IDS.service,
    serviceName: SERVICE_NAME,
    name: 'production',
    baseUrl: 'http://localhost:5201',
    requiresApproval: true,
    currentVersion: '1.4.3',
    currentCommitSha: 'b7e1c02',
    lastDeployedAt: '2026-11-28T14:51:00Z',
    health: 'Healthy',
  },
]

export function matchesService(id: string): boolean {
  return id === IDS.service || id === SERVICE_NAME
}
