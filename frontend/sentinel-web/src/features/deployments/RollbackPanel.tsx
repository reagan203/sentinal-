import { Undo2, XCircle } from 'lucide-react'
import { useState } from 'react'
import type { Remediation } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
import RejectDialogContent from '@/components/RejectDialogContent'
import { Badge } from '@/components/ui/badge'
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
import { formatDateTime } from '@/lib/format'
import { rollbackErrorMessage, useRollbackDecision } from './use-rollback'

/**
 * A proposed rollback (a Remediation of kind Rollback with status Proposed, docs/components/api.md).
 * Only rendered when the API lists one. Approvers can approve or reject it; Viewers see why they cannot (UI-T30).
 */
export default function RollbackPanel({ rollback }: { rollback: Remediation }) {
  return (
    <div className="space-y-3 text-sm">
      <p>
        Sentinel proposed a rollback on {formatDateTime(rollback.createdAt)}. Approving it dispatches the rollback
        workflow to return{' '}
        {rollback.rollback ? (
          <>
            {rollback.rollback.environment} to version <span className="font-mono">{rollback.rollback.targetVersion}</span>
          </>
        ) : (
          'to the last verified version'
        )}
        .
      </p>
      <div className="space-y-1">
        <h3 className="font-medium">Why</h3>
        <p className="[overflow-wrap:anywhere]">{rollback.explanation}</p>
      </div>
      <div className="space-y-1">
        <h3 className="font-medium">Risks</h3>
        <p className="[overflow-wrap:anywhere]">{rollback.risks}</p>
      </div>
      <ApproverOnly
        fallback={<p className="text-muted-foreground">Read-only access. Deciding on a rollback needs the Approver role.</p>}
      >
        <RollbackControls rollbackId={rollback.id} />
      </ApproverOnly>
    </div>
  )
}

type Target = NonNullable<Remediation['rollback']>

const progress: Record<Target['status'], { label: string; tone: 'healthy' | 'degraded' | 'outline'; text: string }> = {
  Proposed: { label: 'Proposed', tone: 'degraded', text: 'Waiting for an Approver.' },
  Approved: { label: 'Approved', tone: 'degraded', text: 'Rollback approved. Sentinel dispatches the rollback workflow.' },
  Dispatched: { label: 'Running', tone: 'degraded', text: 'The rollback workflow is running.' },
  Completed: { label: 'Completed', tone: 'healthy', text: 'The rollback has been deployed.' },
  Rejected: { label: 'Rejected', tone: 'outline', text: 'An Approver turned this rollback down, so nothing was rolled back.' },
  Failed: { label: 'Not carried out', tone: 'outline', text: 'The rollback was replaced, so nothing was rolled back.' },
}

/** A rollback that has been decided: where it goes and how far it got. */
export function RollbackProgress({ rollback }: { rollback: Remediation }) {
  const target = rollback.rollback
  // The target can be unknown; the decision still is not.
  const state = progress[target?.status ?? (rollback.status === 'Approved' || rollback.status === 'Rejected' ? rollback.status : 'Failed')]
  return (
    <div className="space-y-2 text-sm">
      <p className="flex flex-wrap items-center gap-2">
        <Badge variant={state.tone}>
          <span className="sr-only">Rollback status: </span>
          {state.label}
        </Badge>
        {target ? (
          <span>
            {target.environment} to version <span className="font-mono">{target.targetVersion}</span>
          </span>
        ) : null}
      </p>
      <p role="status">{state.text}</p>
    </div>
  )
}

function RollbackControls({ rollbackId }: { rollbackId: string }) {
  const rollback = useRollbackDecision(rollbackId)
  const [open, setOpen] = useState(false)
  const [rejectOpen, setRejectOpen] = useState(false)
  const decided = rollback.approve.isSuccess || rollback.reject.isSuccess
  const rejectError = rollback.reject.error
  const reasonRejected = rejectError instanceof ApiError && rejectError.status === 400
  const rejectMessage = rejectError ? rollbackErrorMessage(rejectError, 'reject') : null
  const pending = rollback.approve.isPending
  const error = rollback.approve.error

  const holdWhilePending = (event: Event) => {
    if (pending) event.preventDefault()
  }

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Rollback decision">
        <Dialog
          open={open}
          onOpenChange={(next) => {
            // Nothing closes the dialog while the approval is being sent.
            if (!next && pending) return
            if (!next && !rollback.approve.isSuccess) rollback.approve.reset()
            setOpen(next)
          }}
        >
          <DialogTrigger asChild>
            <Button variant="destructive" disabled={rollback.busy || decided}>
              <Undo2 aria-hidden="true" />
              Roll back
            </Button>
          </DialogTrigger>
          <DialogContent showCloseButton={!pending} onEscapeKeyDown={holdWhilePending} onInteractOutside={holdWhilePending}>
            <DialogHeader>
              <DialogTitle>Approve this rollback</DialogTitle>
              <DialogDescription>
                Sentinel records your approval and dispatches the rollback workflow. It cannot be undone from here.
              </DialogDescription>
            </DialogHeader>
            {error ? (
              <p role="alert" className="text-sm text-status-critical">
                {rollbackErrorMessage(error)}
              </p>
            ) : null}
            <DialogFooter>
              <Button type="button" variant="outline" onClick={() => setOpen(false)} disabled={pending}>
                Cancel
              </Button>
              <Button
                type="button"
                variant="destructive"
                disabled={pending}
                aria-busy={pending || undefined}
                onClick={() => rollback.submitApprove(() => setOpen(false))}
              >
                {pending ? 'Approving…' : 'Approve rollback'}
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
        <Dialog
          open={rejectOpen}
          onOpenChange={(next) => {
            if (!next && rollback.reject.isPending) return
            if (!next && !rollback.reject.isSuccess) rollback.reject.reset()
            setRejectOpen(next)
          }}
        >
          <DialogTrigger asChild>
            <Button variant="outline" disabled={rollback.busy || decided}>
              <XCircle aria-hidden="true" />
              Reject rollback
            </Button>
          </DialogTrigger>
          <RejectDialogContent
            what="this rollback"
            title="Reject this rollback"
            description="Nothing is rolled back. Sentinel records the reason, and a new rollback can be proposed later."
            submitLabel="Reject rollback"
            pending={rollback.reject.isPending}
            fieldError={reasonRejected ? rejectMessage : null}
            requestError={reasonRejected ? null : rejectMessage}
            onCancel={() => setRejectOpen(false)}
            onSubmit={(reason) => rollback.submitReject(reason, () => setRejectOpen(false))}
          />
        </Dialog>
      </div>
      {rollback.reject.isSuccess ? (
        <p role="status">Rollback rejected. Nothing was rolled back.</p>
      ) : null}
      {rollback.approve.isSuccess ? (
        <p role="status" className="text-status-healthy">
          Rollback approved. Sentinel is dispatching the rollback workflow.
        </p>
      ) : null}
    </div>
  )
}
