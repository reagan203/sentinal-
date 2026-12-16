import { ApiError } from '@/api/http'

/** A sentence for a failed write, e.g. describeError(error, 'add the service'). The server's own words win. */
export function describeError(error: unknown, action: string): string {
  if (!(error instanceof ApiError)) return `Could not ${action}. Check your connection and try again.`
  if (error.isUnauthorized) return `Your session has ended. Sign in again to ${action}.`
  if (error.isForbidden) return `Only an Approver can ${action}.`
  if (error.isConflict || error.isNotFound) return error.problem?.detail ?? `Could not ${action}: it has changed in the meantime.`
  if (error.status === 400) {
    return (
      Object.values(error.fieldErrors ?? {}).flat().join(' ') ||
      error.problem?.detail ||
      `Could not ${action}. Check the form and try again.`
    )
  }
  return `Could not ${action} (HTTP ${error.status}). Try again.`
}
