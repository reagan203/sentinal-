import { ApiError } from '@/api/http'

/** A sentence for a failed write, e.g. describeError(error, 'add the service'). The server's own words win. */
export function describeError(error: unknown, action: string): string {
  if (!(error instanceof ApiError)) return `Could not ${action}. Check your connection and try again.`
  if (error.isUnauthorized) return `Your session has ended. Sign in again to ${action}.`
  if (error.isForbidden) return `Only an Approver can ${action}.`
  if (error.isConflict || error.isNotFound) return error.problem?.detail ?? `Could not ${action}: it has changed in the meantime.`
  if (error.isInvalid) {
    return error.fieldText || error.problem?.detail || `Could not ${action}. Check the form and try again.`
  }
  return `Could not ${action} (HTTP ${error.status}). Try again.`
}

/** A 400's messages by form field. The server's keys may be in camel or Pascal case. Empty for any other error. */
export function fieldErrorsOf<F extends string>(error: unknown, fields: readonly F[]): Partial<Record<F, string>> {
  const errors: Partial<Record<F, string>> = {}
  if (!(error instanceof ApiError) || !error.isInvalid) return errors
  for (const [key, messages] of Object.entries(error.fieldErrors ?? {})) {
    const field = fields.find((candidate) => candidate.toLowerCase() === key.toLowerCase())
    if (field && messages.length > 0) errors[field] = messages.join(' ')
  }
  return errors
}
