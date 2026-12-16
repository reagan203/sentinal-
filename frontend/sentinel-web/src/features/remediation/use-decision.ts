import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import type { Approval } from '@/api/generated/model'
import { approveRemediation, rejectRemediation } from '@/api/generated/remediations/remediations'
import { ApiError } from '@/api/http'
import { newIdempotencyKey } from '@/lib/idempotency'

/**
 * Approve and reject for one remediation. Orval generated these POSTs as query hooks, so the plain
 * request functions are wrapped in mutations here.
 *
 * A ref guard sits in front of each mutation: React state (isPending) only updates after a render,
 * so a fast double click could otherwise send two requests before the button disables (UI-T26).
 */
export function useRemediationDecision(remediationId: string) {
  const queryClient = useQueryClient()
  const inFlight = useRef(false)
  // One key per visit: if the answer to an approval is lost on the way, approving again returns it.
  const [idempotencyKey] = useState(newIdempotencyKey)

  // Everything about this fix and its incident (by id or key) may have changed.
  const refresh = () =>
    queryClient.invalidateQueries({
      predicate: ({ queryKey }: { queryKey: QueryKey }) => {
        const path = typeof queryKey[0] === 'string' ? queryKey[0] : ''
        return path.startsWith(`/remediations/${remediationId}`) || path.startsWith('/incidents')
      },
    })

  const settle = {
    onSettled: (_data: Approval | undefined, error: unknown) => {
      inFlight.current = false
      // A 409 means the page is out of date; a success changes the incident. Either way, reload.
      if (!error || (error instanceof ApiError && error.isConflict)) void refresh()
    },
  }

  const approve = useMutation({
    mutationFn: (comment: string) =>
      approveRemediation(remediationId, comment ? { comment } : {}, { headers: { 'Idempotency-Key': idempotencyKey } }),
    ...settle,
  })
  const reject = useMutation({
    mutationFn: (reason: string) => rejectRemediation(remediationId, { reason }),
    ...settle,
  })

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
    /** True while either request is running. */
    busy: approve.isPending || reject.isPending,
    submitApprove: (comment: string) => guarded(() => approve.mutate(comment)),
    submitReject: (reason: string, onSuccess?: () => void) =>
      guarded(() => reject.mutate(reason, { onSuccess: () => onSuccess?.() })),
  }
}
