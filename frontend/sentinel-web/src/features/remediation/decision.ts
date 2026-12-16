import type { IncidentState, Remediation, ValidationRun } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { stateLabel } from '@/lib/incident-state'

/**
 * When a fix may be approved or rejected. Mirrors the server's guards (docs/components/api.md, PL-18):
 * 409 unless there is no decision yet, the incident is AwaitingApproval, this is the latest attempt,
 * it is not Superseded and, for approve, the latest validation Passed. The server checks all of this
 * again; the UI only explains why a button is disabled.
 */

/** Remediation statuses that mean a decision has already been made or the fix was replaced. */
const DECIDED: ReadonlySet<Remediation['status']> = new Set<Remediation['status']>([
  'Approved',
  'Rejected',
  'PullRequestOpened',
  'Superseded',
])

export function isDecided(status: Remediation['status']): boolean {
  return DECIDED.has(status)
}

/** How often the page re-reads a fix that is still moving. The worker acts on a decision a moment after the API records it. */
export const DECISION_REFRESH_MS = 3_000

/** True while the fix can still change by itself: validating, waiting for a decision, or approved and not yet in a pull request. */
export function isMoving(status: Remediation['status']): boolean {
  return status === 'Proposed' || status === 'Validating' || status === 'Validated' || status === 'Approved'
}

/** The run that counts: the most recently executed one. */
export function latestRun(runs: readonly ValidationRun[]): ValidationRun | null {
  return runs.reduce<ValidationRun | null>(
    (latest, run) => (!latest || Date.parse(run.executedAt) > Date.parse(latest.executedAt) ? run : latest),
    null,
  )
}

export interface DecisionInputs {
  remediation: Remediation
  /** The incident's current state; undefined while it loads. */
  incidentState: IncidentState | undefined
  /** Highest attempt among the incident's remediations; undefined while it loads. */
  latestAttempt: number | undefined
  validation: ValidationRun | null | undefined
}

export interface DecisionRules {
  /** Why Reject is not allowed; empty when it is. */
  rejectBlockers: string[]
  /** Why Approve is not allowed; empty when it is. Includes every reject blocker. */
  approveBlockers: string[]
}

export function decisionRules({ remediation, incidentState, latestAttempt, validation }: DecisionInputs): DecisionRules {
  const common: string[] = []
  if (incidentState === undefined || latestAttempt === undefined) {
    common.push('Checking the incident state…')
  } else {
    if (incidentState !== 'AwaitingApproval') {
      common.push(`The incident is "${stateLabel(incidentState)}", not awaiting approval.`)
    }
    if (remediation.attempt < latestAttempt) {
      common.push(`A newer fix exists (attempt ${latestAttempt}); only the latest attempt can be decided.`)
    }
  }

  const approve = [...common]
  if (validation === undefined) {
    approve.push('Checking the sandbox results…')
  } else if (validation === null) {
    approve.push('The fix has not been validated in the sandbox yet.')
  } else if (validation.outcome !== 'Passed') {
    approve.push(`Sandbox validation ${validation.outcome === 'Failed' ? 'failed' : 'was inconclusive'}; only a passed fix can be approved.`)
  }
  return { rejectBlockers: common, approveBlockers: approve }
}

/** A user-facing sentence for a failed approve or reject. */
export function decisionErrorMessage(error: unknown, action: 'approve' | 'reject'): string {
  const verb = action === 'approve' ? 'approve' : 'reject'
  if (!(error instanceof ApiError)) {
    return `Could not ${verb} the fix. Check your connection and try again.`
  }
  if (error.isUnauthorized) return 'Your session has expired. Sign in again to record a decision.'
  if (error.isForbidden) return `Only an Approver can ${verb} a fix.`
  if (error.isNotFound) return 'This fix no longer exists.'
  if (error.isConflict) {
    const currentState = (error.body as { currentState?: unknown } | undefined)?.currentState
    const detail = error.problem?.detail
    const state = typeof currentState === 'string' ? ` Incident state is now "${stateLabel(currentState as IncidentState)}".` : ''
    return `This fix can no longer be ${verb === 'approve' ? 'approved' : 'rejected'}: ${detail ?? 'it was already decided or its incident moved on.'}${state} The page has been refreshed.`
  }
  if (error.status === 400) {
    return error.fieldErrors?.reason?.join(' ') ?? error.problem?.detail ?? 'The request was not valid.'
  }
  return `Could not ${verb} the fix (HTTP ${error.status}). Try again.`
}
