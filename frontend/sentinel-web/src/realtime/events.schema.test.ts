import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import {
  ApprovalRequiredPayload,
  eventPayloadSchemas,
  eventTypes,
  FindingCreatedPayload,
  IncidentEventEnvelope,
  MAX_PAYLOAD_BYTES,
  parseIncidentEvent,
} from './events.schema'

const INCIDENT_ID = '7b1e3c0a-4d2f-4a8e-9b61-2f0c8d1e1042'
const SERVICE_ID = '5e6d0a2b-0000-4000-8000-000000000101'
const UUID_A = '00000200-0000-4000-8000-000000000200'
const UUID_B = '00000300-0000-4000-8000-000000000300'

function envelope(type: string, payload: unknown, overrides: Record<string, unknown> = {}) {
  return {
    incidentId: INCIDENT_ID,
    incidentKey: 'INC-1042',
    sequence: 1,
    occurredAt: '2026-11-28T14:31:05Z',
    type,
    payload,
    ...overrides,
  }
}

/** One known-valid payload per event type, built from the contract (not copied from fixtures). */
const validPayloads: Record<(typeof eventTypes)[number], unknown> = {
  IncidentDetected: {
    incidentId: INCIDENT_ID,
    serviceId: SERVICE_ID,
    severity: 'Critical',
    rule: 'ErrorRate > 10% (2 windows)',
    triggeringValue: 0.428,
  },
  IncidentStateChanged: { from: 'Detected', to: 'Investigating' },
  InvestigationStarted: { investigationId: UUID_A },
  AgentStarted: { agentRunId: UUID_A, agent: 'Investigation' },
  AgentCompleted: {
    agentRunId: UUID_A,
    agent: 'Investigation',
    succeeded: true,
    summary: '9 evidence items',
    durationMs: 4100,
    tokens: 18400,
  },
  EvidenceCollected: { evidenceId: UUID_A, type: 'Metric', source: 'prometheus', summary: 'error_rate 42.8%' },
  FindingCreated: { findingId: UUID_A, kind: 'RootCause', confidence: 0.91, evidenceIds: [UUID_B] },
  RemediationGenerated: { remediationId: UUID_A, filesChanged: ['PaymentProcessor.cs'], linesChanged: 31 },
  ValidationCompleted: { validationRunId: UUID_A, outcome: 'Passed', passed: 48, failed: 0, durationMs: 41000 },
  ApprovalRequired: { remediationId: UUID_A },
  ApprovalRecorded: { approvalId: UUID_A, decision: 'Approved', userId: SERVICE_ID },
  PullRequestOpened: {
    number: 57,
    url: 'https://github.com/example-org/sentinel-demo/pull/57',
    branch: 'sentinel/fix-INC-1042',
  },
  PipelineStageChanged: {
    pipelineRunId: UUID_A,
    workflow: 'ci.yml',
    status: 'Queued',
    url: 'https://github.com/example-org/sentinel-demo/actions/runs/1188233',
  },
  DeploymentRecorded: {
    deploymentId: UUID_A,
    environment: 'staging',
    version: '1.4.3',
    commitSha: 'b7e1c02',
    type: 'Fix',
  },
  DeploymentVerified: {
    deploymentId: UUID_A,
    result: 'Passed',
    baseline: { errorRate: 0.428, p95Ms: 3120, poolPct: 100 },
    post: { errorRate: 0.004, p95Ms: 180, poolPct: 22 },
  },
  RollbackTriggered: { deploymentId: UUID_A, targetVersion: '1.4.1' },
  IncidentEscalated: { reason: 'Rollback verification failed', lastState: 'RolledBack' },
  IncidentResolved: { resolvedAt: '2026-11-28T14:52:40Z', durationSeconds: 1295 },
}

describe('IncidentEventEnvelope', () => {
  it('declares exactly the 18 contract event types', () => {
    expect(eventTypes).toHaveLength(18)
    expect(Object.keys(eventPayloadSchemas).sort()).toEqual([...eventTypes].sort())
  })

  it('accepts a valid envelope for every one of the 18 event types', () => {
    for (const type of eventTypes) {
      const result = IncidentEventEnvelope.safeParse(envelope(type, validPayloads[type]))
      expect(result.success, `${type} should be valid`).toBe(true)
    }
  })

  it('rejects an invalid incidentId (not a UUID)', () => {
    const result = IncidentEventEnvelope.safeParse(
      envelope('InvestigationStarted', validPayloads.InvestigationStarted, { incidentId: 'not-a-uuid' }),
    )
    expect(result.success).toBe(false)
  })

  it('rejects an incidentKey that is not INC-n', () => {
    const result = IncidentEventEnvelope.safeParse(
      envelope('InvestigationStarted', validPayloads.InvestigationStarted, { incidentKey: 'INCIDENT-1042' }),
    )
    expect(result.success).toBe(false)
  })

  it('rejects sequence 0 (must be >= 1)', () => {
    const result = IncidentEventEnvelope.safeParse(
      envelope('InvestigationStarted', validPayloads.InvestigationStarted, { sequence: 0 }),
    )
    expect(result.success).toBe(false)
  })

  it('rejects an unknown event type', () => {
    const result = IncidentEventEnvelope.safeParse(envelope('SomethingElse', {}))
    expect(result.success).toBe(false)
  })

  it('rejects unexpected envelope properties', () => {
    const result = IncidentEventEnvelope.safeParse(
      envelope('InvestigationStarted', validPayloads.InvestigationStarted, { surprise: true }),
    )
    expect(result.success).toBe(false)
  })

  it('rejects a payload larger than 16 KB', () => {
    const bigFiles = Array.from({ length: 60 }, (_, i) => `src/VeryLongFileName-${i}-`.padEnd(400, 'x'))
    const payload = { remediationId: UUID_A, filesChanged: bigFiles, linesChanged: 1 }
    expect(new TextEncoder().encode(JSON.stringify(payload)).length).toBeGreaterThan(MAX_PAYLOAD_BYTES)

    const result = IncidentEventEnvelope.safeParse(envelope('RemediationGenerated', payload))
    expect(result.success).toBe(false)
  })

  it('parseIncidentEvent returns a typed envelope', () => {
    const parsed = parseIncidentEvent(envelope('IncidentResolved', validPayloads.IncidentResolved))
    expect(parsed.type).toBe('IncidentResolved')
  })
})

describe('optional payload fields', () => {
  it('accepts FindingCreated without summary, description or disproof', () => {
    expect(
      FindingCreatedPayload.safeParse({
        findingId: UUID_A,
        kind: 'Hypothesis',
        confidence: 0.22,
        evidenceIds: [UUID_B],
      }).success,
    ).toBe(true)
  })

  it('accepts FindingCreated with all optional fields present', () => {
    expect(
      FindingCreatedPayload.safeParse({
        findingId: UUID_A,
        kind: 'RootCause',
        confidence: 0.91,
        evidenceIds: [UUID_B],
        summary: 'Connection leak',
        description: 'Connections not released in ProcessPaymentAsync',
        disproof: null,
      }).success,
    ).toBe(true)
  })
})

describe('ApprovalRequired exclusive identifiers', () => {
  it('accepts a remediationId alone', () => {
    expect(ApprovalRequiredPayload.safeParse({ remediationId: UUID_A }).success).toBe(true)
  })

  it('accepts a rollbackId alone', () => {
    expect(ApprovalRequiredPayload.safeParse({ rollbackId: UUID_A }).success).toBe(true)
  })

  it('rejects both at once', () => {
    expect(ApprovalRequiredPayload.safeParse({ remediationId: UUID_A, rollbackId: UUID_B }).success).toBe(false)
  })

  it('rejects neither', () => {
    expect(ApprovalRequiredPayload.safeParse({}).success).toBe(false)
  })
})

// --- Fixture consistency -----------------------------------------------------------------------
// Fixtures are replay inputs ({ offsetMs, type, payload }) WITHOUT envelope fields, so each
// payload is validated against its per-type schema, never against the full envelope.

interface FixtureEntry {
  type: string
  payload: unknown
}

function loadFixture(relativeToRepoRoot: string): unknown {
  // Vitest runs with cwd = frontend/sentinel-web; the repo root is two levels up.
  const path = resolve(process.cwd(), '..', '..', relativeToRepoRoot)
  return JSON.parse(readFileSync(path, 'utf8'))
}

describe('fixture payloads match the per-type schemas', () => {
  const happyEvents = (loadFixture('fixtures/inc-1042/events.json') as { events: FixtureEntry[] }).events
  const failureEvents = loadFixture('fixtures/inc-1042/events-failure-paths.json') as FixtureEntry[]

  it('has 64 happy-path events', () => {
    expect(happyEvents).toHaveLength(64)
  })

  it('validates every happy-path payload against its event type schema', () => {
    for (const [index, entry] of happyEvents.entries()) {
      const schema = eventPayloadSchemas[entry.type as keyof typeof eventPayloadSchemas]
      expect(schema, `unknown type at index ${index}: ${entry.type}`).toBeDefined()
      const result = schema.safeParse(entry.payload)
      expect(result.success, `event ${index} (${entry.type}) should validate`).toBe(true)
    }
  })

  it('validates the failure-path payloads (RollbackTriggered, IncidentEscalated)', () => {
    expect(failureEvents.map((e) => e.type)).toEqual(['RollbackTriggered', 'IncidentEscalated'])
    for (const entry of failureEvents) {
      const schema = eventPayloadSchemas[entry.type as keyof typeof eventPayloadSchemas]
      expect(schema.safeParse(entry.payload).success).toBe(true)
    }
  })

  it('exercises all 18 event types across the happy and failure fixtures combined', () => {
    const seen = new Set([...happyEvents, ...failureEvents].map((e) => e.type))
    expect(seen).toEqual(new Set(eventTypes))
  })
})
