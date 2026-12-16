import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { CheckCheck, Play } from 'lucide-react'
import { useState } from 'react'
import { closeIncident, investigateIncident } from '@/api/generated/incidents/incidents'
import type { IncidentState } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from '@/components/ui/dialog'

/** The only states a person may close from; the server checks again (IncidentCommands.Closable). */
const CLOSABLE: ReadonlySet<IncidentState> = new Set<IncidentState>(['Resolved', 'Escalated', 'NeedsHumanInvestigation'])

function actionError(error: unknown, action: string): string {
  if (!(error instanceof ApiError)) return `Could not ${action}. Check your connection and try again.`
  if (error.isForbidden) return `Only an Approver can ${action}.`
  if (error.isConflict) return error.problem?.detail ?? `Could not ${action}: the incident has moved on.`
  return `Could not ${action} (HTTP ${error.status}). Try again.`
}

/**
 * What an Approver can do to the incident itself: start the investigation of one that was reported by
 * hand, and close one that is finished or was handed to a person. Nothing shows when neither applies.
 */
export default function IncidentActions({ incidentId, state }: { incidentId: string; state: IncidentState }) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const refresh = () =>
    queryClient.invalidateQueries({
      predicate: ({ queryKey }: { queryKey: QueryKey }) =>
        typeof queryKey[0] === 'string' && queryKey[0].startsWith('/incidents'),
    })
  const investigate = useMutation({ mutationFn: () => investigateIncident(incidentId), onSettled: refresh })
  const close = useMutation({
    mutationFn: () => closeIncident(incidentId),
    onSuccess: () => setOpen(false),
    onSettled: refresh,
  })

  const canStart = state === 'Detected'
  const canClose = CLOSABLE.has(state)
  if (!canStart && !canClose) return null

  return (
    <ApproverOnly>
      <div className="flex flex-wrap items-center gap-3">
        {canStart ? (
          <Button
            size="sm"
            variant="outline"
            disabled={investigate.isPending || investigate.isSuccess}
            onClick={() => investigate.mutate()}
          >
            <Play aria-hidden="true" />
            {investigate.isSuccess ? 'Investigation queued' : 'Start investigation'}
          </Button>
        ) : null}
        {canClose ? (
          <Dialog
            open={open}
            onOpenChange={(next) => {
              if (close.isPending) return
              if (next) close.reset()
              setOpen(next)
            }}
          >
            <DialogTrigger asChild>
              <Button size="sm" variant="outline">
                <CheckCheck aria-hidden="true" />
                Close incident
              </Button>
            </DialogTrigger>
            <DialogContent showCloseButton={!close.isPending}>
              <DialogHeader>
                <DialogTitle>Close this incident</DialogTitle>
                <DialogDescription>
                  {state === 'Resolved'
                    ? 'The incident is resolved. Closing it ends the case.'
                    : 'Sentinel could not finish this one. Close it once a person has dealt with the problem.'}{' '}
                  A closed incident cannot be reopened.
                </DialogDescription>
              </DialogHeader>
              {close.isError ? (
                <p role="alert" className="text-sm text-status-critical">
                  {actionError(close.error, 'close the incident')}
                </p>
              ) : null}
              <DialogFooter>
                <Button type="button" variant="outline" onClick={() => setOpen(false)} disabled={close.isPending}>
                  Cancel
                </Button>
                <Button type="button" onClick={() => close.mutate()} disabled={close.isPending}>
                  {close.isPending ? 'Closing…' : 'Close incident'}
                </Button>
              </DialogFooter>
            </DialogContent>
          </Dialog>
        ) : null}
        {investigate.isError ? (
          <p role="alert" className="text-sm text-status-critical">
            {actionError(investigate.error, 'start the investigation')}
          </p>
        ) : null}
      </div>
    </ApproverOnly>
  )
}
