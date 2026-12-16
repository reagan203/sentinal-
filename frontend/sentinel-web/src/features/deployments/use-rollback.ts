import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useRef } from 'react'
import { approveRollback, rejectRollback } from '@/api/generated/deployments/deployments'
import { ApiError } from '@/api/http'

/**
 * Approves or rejects a proposed rollback (POST /rollbacks/{id}/approve and /reject). Orval generated the
 * POSTs as query hooks, so the plain requests are wrapped in mutations, with the same ref guard as the fix decision
 * (UI-08): isPending only updates after a render, so a fast double click could otherwise send two
 * requests (UI-T30).
 */
export function useRollbackDecision(rollbackId: string) {
  const queryClient = useQueryClient()
  const inFlight = useRef(false)

  // The rollback is a remediation of its incident; deployments and environments change after it.
  const refresh = () =>
    queryClient.invalidateQueries({
      predicate: ({ queryKey }: { queryKey: QueryKey }) => {
        const path = typeof queryKey[0] === 'string' ? queryKey[0] : ''
        return (
          path.startsWith('/incidents') ||
          path.startsWith('/remediations') ||
          path.startsWith('/services') ||
          path.startsWith('/deployments') ||
          path === '/environments'
        )
      },
    })

  const settle = {
    onSettled: (_data: unknown, error: unknown) => {
      inFlight.current = false
      // A 409 means the page is out of date; a success changes the incident. Either way, reload.
      if (!error || (error instanceof ApiError && error.isConflict)) void refresh()
    },
  }
  const approve = useMutation({ mutationFn: () => approveRollback(rollbackId), ...settle })
  const reject = useMutation({ mutationFn: (reason: string) => rejectRollback(rollbackId, { reason }), ...settle })

  /** Starts a request unless one is already running. Returns false when it was ignored. */
  function guarded(start: () => void): boolean {
    if (inFlight.current) return false
    inFlight.current = true
    start()
    return true
  }

  return {
    approve,
    reject,
    busy: approve.isPending || reject.isPending,
    submitApprove: (onSuccess?: () => void) => guarded(() => approve.mutate(undefined, { onSuccess: () => onSuccess?.() })),
    submitReject: (reason: string, onSuccess?: () => void) =>
      guarded(() => reject.mutate(reason, { onSuccess: () => onSuccess?.() })),
  }
}

/** A user-facing sentence for a failed rollback decision. */
export function rollbackErrorMessage(error: unknown, action: 'approve' | 'reject' = 'approve'): string {
  if (!(error instanceof ApiError)) return `Could not ${action} the rollback. Check your connection and try again.`
  if (error.isUnauthorized) return `Your session has expired. Sign in again to ${action} the rollback.`
  if (error.isForbidden) return `Only an Approver can ${action} a rollback.`
  if (error.isNotFound) return 'This rollback no longer exists.'
  if (error.isConflict) {
    const detail = error.problem?.detail ?? 'it was already decided.'
    return `This rollback can no longer be ${action === 'approve' ? 'approved' : 'rejected'}: ${detail} The page has been refreshed.`
  }
  if (error.status === 400) return Object.values(error.fieldErrors ?? {}).flat().join(' ') || 'Give another reason.'
  return `Could not ${action} the rollback (HTTP ${error.status}). Try again.`
}
