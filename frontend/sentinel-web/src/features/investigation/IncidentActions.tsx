import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { CheckCheck, Play } from 'lucide-react'
import { useState } from 'react'
import { closeIncident, investigateIncident } from '@/api/generated/incidents/incidents'
import { closeIncidentRequestReasonMax as REASON_MAX, type IncidentState } from '@/api/generated/model'
import { ApproverOnly } from '@/auth/guards'
import Field, { fieldClass } from '@/components/Field'
import FormDialog from '@/components/FormDialog'
import { Button } from '@/components/ui/button'
import { describeError } from '@/lib/api-error'

/** The only states a person may close from; the server checks again (IncidentCommands.Closable). */
const CLOSABLE: ReadonlySet<IncidentState> = new Set<IncidentState>(['Detected', 'Resolved', 'Escalated', 'NeedsHumanInvestigation'])

function closeText(state: IncidentState): string {
  if (state === 'Detected') return 'For a false alarm or a duplicate: Sentinel will not investigate it.'
  if (state === 'Resolved') return 'The incident is resolved. Closing it ends the case.'
  return 'Sentinel could not finish this one. Close it once a person has dealt with the problem.'
}

/**
 * What an Approver can do to the incident itself: start the investigation of one that was reported by
 * hand, and close one that is a false alarm, is finished or was handed to a person. Nothing shows when neither applies.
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
    mutationFn: (reason: string) => closeIncident(incidentId, reason ? { reason } : {}),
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
          <FormDialog
            trigger={
              <Button size="sm" variant="outline">
                <CheckCheck aria-hidden="true" />
                Close incident
              </Button>
            }
            title="Close this incident"
            description={`${closeText(state)} A closed incident cannot be reopened.`}
            submitLabel="Close incident"
            pendingLabel="Closing…"
            open={open}
            onOpenChange={(next) => {
              if (next) close.reset()
              setOpen(next)
            }}
            pending={close.isPending}
            error={close.isError ? describeError(close.error, 'close the incident') : null}
            onSubmit={(form) => close.mutate(String(form.get('reason') ?? '').trim())}
          >
            <Field label="Reason (optional)" hint="Shown on the timeline.">
              {(props) => (
                <textarea {...props} name="reason" rows={3} maxLength={REASON_MAX} className={`${fieldClass} py-2`} />
              )}
            </Field>
          </FormDialog>
        ) : null}
        {investigate.isError ? (
          <p role="alert" className="text-sm text-status-critical">
            {describeError(investigate.error, 'start the investigation')}
          </p>
        ) : null}
      </div>
    </ApproverOnly>
  )
}
