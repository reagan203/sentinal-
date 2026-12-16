import type { PipelineRun } from '@/api/generated/model'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'

/**
 * Pipeline stages for the Deployments screen (UI-09, UI-T27).
 *
 * A stage is one GitHub Actions job: the PipelineRun rows from GET /remediations/{id}/pipeline
 * (REST, the source of truth) and the PipelineStageChanged events, keyed by run id and job. No
 * stage is invented: only the jobs the API or the events name are shown, in the order they first
 * appear.
 */
export interface Stage {
  key: string
  runId: string
  workflow: string
  job: string | null
  status: PipelineRun['status']
  conclusion: PipelineRun['conclusion']
  url: string
}

const progress: Record<PipelineRun['status'], number> = { Queued: 0, InProgress: 1, Completed: 2 }

const stageKey = (runId: string, job: string | null | undefined) => `${runId}:${job ?? ''}`

export interface StageInputs {
  /** REST rows; undefined while loading or when there is no pipeline. */
  runs: readonly PipelineRun[] | undefined
  /** The incident timeline, already ordered by sequence and free of duplicates. */
  events: readonly IncidentEventEnvelope[]
  /**
   * False in the MSW replay: the mock REST answer is the finished pipeline, so only the stages the
   * replayed events have announced are shown, as they announce them (same rule as Investigation).
   */
  restIsCurrent: boolean
}

/**
 * Merges REST and events. A stage never moves backwards (Queued, InProgress, Completed): an event
 * older than the REST snapshot cannot undo it, and among events the later sequence wins. The
 * timeline reducer has already dropped duplicates and sorted by sequence, so events that arrive
 * out of order are applied in sequence order.
 */
export function buildStages({ runs, events, restIsCurrent }: StageInputs): Stage[] {
  const stages = new Map<string, Stage>()

  if (restIsCurrent) {
    for (const run of runs ?? []) {
      const key = stageKey(run.id, run.job)
      stages.set(key, {
        key,
        runId: run.id,
        workflow: run.workflow,
        job: run.job,
        status: run.status,
        conclusion: run.conclusion,
        url: run.url,
      })
    }
  }

  for (const event of events) {
    if (event.type !== 'PipelineStageChanged') continue
    const { pipelineRunId, workflow, job, status, conclusion, url } = event.payload
    const key = stageKey(pipelineRunId, job)
    const current = stages.get(key)
    if (current && progress[status] < progress[current.status]) continue
    stages.set(key, {
      key,
      runId: pipelineRunId,
      workflow,
      job: job ?? null,
      status,
      conclusion: conclusion ?? null,
      url,
    })
  }

  return [...stages.values()]
}

/** GitHub is waiting for a reviewer: the job has not run and GitHub reports ActionRequired. */
export function isWaitingForApproval(stage: Stage): boolean {
  return stage.status !== 'Completed' && stage.conclusion === 'ActionRequired'
}

/** The URL, if it is an absolute https: URL; anything else is not linked. */
export function safeHttpsUrl(value: string | null | undefined): string | null {
  if (!value) return null
  try {
    const url = new URL(value)
    return url.protocol === 'https:' ? url.href : null
  } catch {
    return null
  }
}

export type StageTone = 'healthy' | 'degraded' | 'critical' | 'outline' | 'secondary'

/** What a stage shows: a short status label and its tone. */
export function stageStatus(stage: Stage): { label: string; tone: StageTone } {
  if (isWaitingForApproval(stage)) return { label: 'Waiting for approval', tone: 'degraded' }
  if (stage.status === 'Queued') return { label: 'Queued', tone: 'outline' }
  if (stage.status === 'InProgress') return { label: 'In progress', tone: 'secondary' }
  switch (stage.conclusion) {
    case 'Success':
      return { label: 'Succeeded', tone: 'healthy' }
    case 'Failure':
      return { label: 'Failed', tone: 'critical' }
    case 'TimedOut':
      return { label: 'Timed out', tone: 'critical' }
    case 'Cancelled':
      return { label: 'Cancelled', tone: 'outline' }
    case 'Skipped':
      return { label: 'Skipped', tone: 'outline' }
    case 'ActionRequired':
      return { label: 'Action required', tone: 'degraded' }
    case 'Neutral':
      return { label: 'Neutral', tone: 'outline' }
    case 'Stale':
      return { label: 'Stale', tone: 'outline' }
    default:
      return { label: 'Completed', tone: 'outline' }
  }
}
