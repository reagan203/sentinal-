/**
 * SignalR incident-event schemas (UI-03.2).
 *
 * Hand-authored Zod mirror of contracts/events.schema.json (SRS 10.2 / 10.3), which is the
 * authoritative contract — NOT the fixtures. Fixtures (fixtures/inc-1042/*.json) are replay
 * inputs carrying only { offsetMs, type, payload }; they are not full envelopes and must not be
 * validated against this schema directly. The runtime assembles a full envelope (incidentId,
 * incidentKey, sequence, occurredAt) before an event reaches this boundary (UI-03.3).
 *
 * These are hand-written rather than Orval-generated because events.schema.json is a standalone
 * JSON Schema (SignalR envelope), not part of the OpenAPI document Orval reads. The envelope's
 * `IncidentEvent` shape in OpenAPI is intentionally loose (payload: record); the precise 18
 * payloads live here.
 */
import * as z from 'zod'

/** Payloads are capped at 16 KB by the contract (events.schema.json description; deep-end R2). */
export const MAX_PAYLOAD_BYTES = 16 * 1024

// --- Shared enumerations (events.schema.json $defs + SRS 10.2) ----------------------------------

/** The 25 incident lifecycle states (events.schema.json #/$defs/IncidentState). */
export const incidentStates = [
  'Detected',
  'Investigating',
  'Diagnosing',
  'AnalyzingCode',
  'Remediating',
  'Validating',
  'AwaitingApproval',
  'Approved',
  'PullRequestOpened',
  'CIRunning',
  'DeployingStaging',
  'VerifyingStaging',
  'AwaitingProductionApproval',
  'DeployingProduction',
  'VerifyingRecovery',
  'Resolved',
  'Closed',
  'NeedsHumanInvestigation',
  'Escalated',
  'ValidationFailed',
  'Rejected',
  'CIFailed',
  'StagingRegression',
  'RollingBack',
  'RolledBack',
] as const
export const IncidentStateSchema = z.enum(incidentStates)

/** The 18 event types (events.schema.json type enum / SRS 10.2). */
export const eventTypes = [
  'IncidentDetected',
  'IncidentStateChanged',
  'InvestigationStarted',
  'AgentStarted',
  'AgentCompleted',
  'EvidenceCollected',
  'FindingCreated',
  'RemediationGenerated',
  'ValidationCompleted',
  'ApprovalRequired',
  'ApprovalRecorded',
  'PullRequestOpened',
  'PipelineStageChanged',
  'DeploymentRecorded',
  'DeploymentVerified',
  'RollbackTriggered',
  'IncidentEscalated',
  'IncidentResolved',
] as const
export const EventTypeSchema = z.enum(eventTypes)

const SeveritySchema = z.enum(['Low', 'Medium', 'High', 'Critical'])
const EvidenceTypeSchema = z.enum(['Metric', 'Log', 'Trace', 'Deployment', 'Commit', 'CodeRef'])
const FindingKindSchema = z.enum(['Hypothesis', 'RootCause', 'CodeLocation'])
const ValidationOutcomeSchema = z.enum(['Passed', 'Failed', 'Inconclusive'])
const ApprovalDecisionSchema = z.enum(['Approved', 'Rejected'])
const PipelineStatusSchema = z.enum(['Queued', 'InProgress', 'Completed'])
const PipelineConclusionSchema = z.enum([
  'Success',
  'Failure',
  'Cancelled',
  'Skipped',
  'TimedOut',
  'ActionRequired',
  'Neutral',
  'Stale',
])
const DeploymentEnvironmentSchema = z.enum(['staging', 'production'])
const DeploymentTypeSchema = z.enum(['Normal', 'Fix', 'Rollback'])
const VerificationResultSchema = z.enum(['Pending', 'Passed', 'Failed', 'Inconclusive'])

/** Golden-signal snapshot (DeploymentVerified baseline/post); every field optional. */
const GoldenSignalsSchema = z.strictObject({
  errorRate: z.number().optional(),
  p95Ms: z.number().optional(),
  poolPct: z.number().optional(),
  requests: z.int().optional(),
})

// --- Per-type payload schemas (events.schema.json #/$defs/*Payload) -----------------------------
// `strictObject` rejects unexpected keys (additionalProperties: false). summary/description/
// disproof are optional exactly where the contract leaves them out of `required`.

export const IncidentDetectedPayload = z.strictObject({
  incidentId: z.uuid(),
  serviceId: z.uuid(),
  severity: SeveritySchema,
  rule: z.string().max(500),
  triggeringValue: z.number(),
})

export const IncidentStateChangedPayload = z.strictObject({
  from: IncidentStateSchema,
  to: IncidentStateSchema,
  reason: z.string().max(500).nullable().optional(),
})

export const InvestigationStartedPayload = z.strictObject({
  investigationId: z.uuid(),
})

export const AgentStartedPayload = z.strictObject({
  agentRunId: z.uuid(),
  agent: z.string().max(500),
})

export const AgentCompletedPayload = z.strictObject({
  agentRunId: z.uuid(),
  agent: z.string().max(500),
  succeeded: z.boolean(),
  summary: z.string().max(280),
  durationMs: z.int(),
  tokens: z.int(),
})

export const EvidenceCollectedPayload = z.strictObject({
  evidenceId: z.uuid(),
  type: EvidenceTypeSchema,
  source: z.string().max(500),
  summary: z.string().max(280),
})

export const FindingCreatedPayload = z.strictObject({
  findingId: z.uuid(),
  kind: FindingKindSchema,
  confidence: z.number().min(0).max(1),
  evidenceIds: z.array(z.uuid()),
  summary: z.string().max(280).optional(),
  description: z.string().max(280).optional(),
  disproof: z.string().max(500).nullable().optional(),
})

export const RemediationGeneratedPayload = z.strictObject({
  remediationId: z.uuid(),
  filesChanged: z.array(z.string().max(500)),
  linesChanged: z.int(),
})

export const ValidationCompletedPayload = z.strictObject({
  validationRunId: z.uuid(),
  outcome: ValidationOutcomeSchema,
  passed: z.int(),
  failed: z.int(),
  durationMs: z.int(),
})

/** ApprovalRequired: exactly one of remediationId or rollbackId (events.schema.json oneOf). */
export const ApprovalRequiredPayload = z
  .strictObject({
    remediationId: z.uuid().optional(),
    rollbackId: z.uuid().optional(),
  })
  .refine((p) => (p.remediationId === undefined) !== (p.rollbackId === undefined), {
    message: 'exactly one of remediationId or rollbackId is required',
  })

export const ApprovalRecordedPayload = z.strictObject({
  approvalId: z.uuid(),
  decision: ApprovalDecisionSchema,
  userId: z.uuid(),
  reason: z.string().max(500).nullable().optional(),
})

export const PullRequestOpenedPayload = z.strictObject({
  number: z.int(),
  url: z.url(),
  branch: z.string().max(500),
})

export const PipelineStageChangedPayload = z.strictObject({
  pipelineRunId: z.uuid(),
  workflow: z.string().max(500),
  job: z.string().max(500).nullable().optional(),
  status: PipelineStatusSchema,
  conclusion: PipelineConclusionSchema.nullable().optional(),
  url: z.string().max(500),
})

export const DeploymentRecordedPayload = z.strictObject({
  deploymentId: z.uuid(),
  environment: DeploymentEnvironmentSchema,
  version: z.string().max(500),
  commitSha: z.string().max(500),
  type: DeploymentTypeSchema,
})

export const DeploymentVerifiedPayload = z.strictObject({
  deploymentId: z.uuid(),
  result: VerificationResultSchema,
  baseline: GoldenSignalsSchema,
  post: GoldenSignalsSchema,
})

export const RollbackTriggeredPayload = z.strictObject({
  deploymentId: z.uuid(),
  targetVersion: z.string().max(500),
})

export const IncidentEscalatedPayload = z.strictObject({
  reason: z.string().max(280),
  lastState: IncidentStateSchema,
})

export const IncidentResolvedPayload = z.strictObject({
  resolvedAt: z.iso.datetime({ offset: true }),
  durationSeconds: z.int(),
})

/** Payload schema per event type, for targeted validation and tests. */
export const eventPayloadSchemas = {
  IncidentDetected: IncidentDetectedPayload,
  IncidentStateChanged: IncidentStateChangedPayload,
  InvestigationStarted: InvestigationStartedPayload,
  AgentStarted: AgentStartedPayload,
  AgentCompleted: AgentCompletedPayload,
  EvidenceCollected: EvidenceCollectedPayload,
  FindingCreated: FindingCreatedPayload,
  RemediationGenerated: RemediationGeneratedPayload,
  ValidationCompleted: ValidationCompletedPayload,
  ApprovalRequired: ApprovalRequiredPayload,
  ApprovalRecorded: ApprovalRecordedPayload,
  PullRequestOpened: PullRequestOpenedPayload,
  PipelineStageChanged: PipelineStageChangedPayload,
  DeploymentRecorded: DeploymentRecordedPayload,
  DeploymentVerified: DeploymentVerifiedPayload,
  RollbackTriggered: RollbackTriggeredPayload,
  IncidentEscalated: IncidentEscalatedPayload,
  IncidentResolved: IncidentResolvedPayload,
} as const

// --- Envelope (events.schema.json root; additionalProperties: false) ----------------------------

/** Fields shared by every envelope, minus the discriminating `type` and its `payload`. */
const envelopeBase = {
  incidentId: z.uuid(),
  incidentKey: z.string().regex(/^INC-[0-9]+$/),
  sequence: z.int().min(1),
  occurredAt: z.iso.datetime({ offset: true }),
}

function event<T extends (typeof eventTypes)[number], P extends z.ZodTypeAny>(type: T, payload: P) {
  return z.strictObject({
    ...envelopeBase,
    type: z.literal(type),
    payload,
  })
}

/**
 * Discriminated union of all 18 envelope variants, keyed on `type`. Rejects unknown event types,
 * unexpected envelope keys, and (via the refinement) payloads over 16 KB.
 */
export const IncidentEventEnvelope = z
  .discriminatedUnion('type', [
    event('IncidentDetected', IncidentDetectedPayload),
    event('IncidentStateChanged', IncidentStateChangedPayload),
    event('InvestigationStarted', InvestigationStartedPayload),
    event('AgentStarted', AgentStartedPayload),
    event('AgentCompleted', AgentCompletedPayload),
    event('EvidenceCollected', EvidenceCollectedPayload),
    event('FindingCreated', FindingCreatedPayload),
    event('RemediationGenerated', RemediationGeneratedPayload),
    event('ValidationCompleted', ValidationCompletedPayload),
    event('ApprovalRequired', ApprovalRequiredPayload),
    event('ApprovalRecorded', ApprovalRecordedPayload),
    event('PullRequestOpened', PullRequestOpenedPayload),
    event('PipelineStageChanged', PipelineStageChangedPayload),
    event('DeploymentRecorded', DeploymentRecordedPayload),
    event('DeploymentVerified', DeploymentVerifiedPayload),
    event('RollbackTriggered', RollbackTriggeredPayload),
    event('IncidentEscalated', IncidentEscalatedPayload),
    event('IncidentResolved', IncidentResolvedPayload),
  ])
  .superRefine((envelope, ctx) => {
    const bytes = new TextEncoder().encode(JSON.stringify(envelope.payload)).length
    if (bytes > MAX_PAYLOAD_BYTES) {
      ctx.addIssue({
        code: 'custom',
        message: `payload exceeds the ${MAX_PAYLOAD_BYTES}-byte limit (${bytes} bytes)`,
        path: ['payload'],
      })
    }
  })

/** A validated incident event envelope. */
export type IncidentEventEnvelope = z.infer<typeof IncidentEventEnvelope>

/** Parses an unknown value into a typed envelope, throwing on any contract violation. */
export function parseIncidentEvent(data: unknown): IncidentEventEnvelope {
  return IncidentEventEnvelope.parse(data)
}

/** Non-throwing variant for the SignalR boundary (UI-03.3) to drop/log malformed events. */
export function safeParseIncidentEvent(data: unknown) {
  return IncidentEventEnvelope.safeParse(data)
}
