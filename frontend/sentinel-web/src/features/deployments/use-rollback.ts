import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useRef } from 'react'
import { approveRollback } from '@/api/generated/deployments/deployments'
import { ApiError } from '@/api/http'

/**
 * Approves a proposed rollback (POST /rollbacks/{id}/approve). Orval generated the POST as a query
 * hook, so the plain request is wrapped in a mutation, with the same ref guard as the fix decision
 * (UI-08): isPending only updates after a render, so a fast double click could otherwise send two
 * requests (UI-T30).
 */
export function useRollbackApproval(rollbackId: string) {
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

  const approve = useMutation({
    mutationFn: () => approveRollback(rollbackId),
    onSettled: (_data, error) => {
      inFlight.current = false
      // A 409 means the page is out of date; a success changes the incident. Either way, reload.
      if (!error || (error instanceof ApiError && error.isConflict)) void refresh()
    },
  })

  return {
    approve,
    /** Sends the approval unless one is already running. Returns false when it was ignored. */
    submit(onSuccess?: () => void): boolean {
      if (inFlight.current) return false
      inFlight.current = true
      approve.mutate(undefined, { onSuccess: () => onSuccess?.() })
      return true
    },
  }
}

/** A user-facing sentence for a failed rollback approval. */
export function rollbackErrorMessage(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not approve the rollback. Check your connection and try again.'
  if (error.isUnauthorized) return 'Your session has expired. Sign in again to approve the rollback.'
  if (error.isForbidden) return 'Only an Approver can approve a rollback.'
  if (error.isNotFound) return 'This rollback no longer exists.'
  if (error.isConflict) {
    const detail = error.problem?.detail ?? 'it was already decided.'
    return `This rollback can no longer be approved: ${detail} The page has been refreshed.`
  }
  return `Could not approve the rollback (HTTP ${error.status}). Try again.`
}
