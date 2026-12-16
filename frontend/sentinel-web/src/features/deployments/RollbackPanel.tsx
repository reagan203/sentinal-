import { Undo2 } from 'lucide-react'
import { useState } from 'react'
import type { Remediation } from '@/api/generated/model'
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
import { formatDateTime } from '@/lib/format'
import { rollbackErrorMessage, useRollbackApproval } from './use-rollback'

/**
 * A proposed rollback (a Remediation of kind Rollback with status Proposed, docs/components/api.md).
 * Only rendered when the API lists one. Approvers can approve it; Viewers see why they cannot (UI-T30).
 */
export default function RollbackPanel({ rollback }: { rollback: Remediation }) {
  return (
    <div className="space-y-3 text-sm">
      <p>
        Sentinel proposed a rollback on {formatDateTime(rollback.createdAt)}. Approving it dispatches the rollback
        workflow to the last verified version.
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
        fallback={<p className="text-muted-foreground">Read-only access. Approving a rollback needs the Approver role.</p>}
      >
        <RollbackControls rollbackId={rollback.id} />
      </ApproverOnly>
    </div>
  )
}

function RollbackControls({ rollbackId }: { rollbackId: string }) {
  const rollback = useRollbackApproval(rollbackId)
  const [open, setOpen] = useState(false)
  const pending = rollback.approve.isPending
  const error = rollback.approve.error

  const holdWhilePending = (event: Event) => {
    if (pending) event.preventDefault()
  }

  return (
    <div className="space-y-3">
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
          <Button variant="destructive" disabled={pending || rollback.approve.isSuccess}>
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
              onClick={() => rollback.submit(() => setOpen(false))}
            >
              {pending ? 'Approving…' : 'Approve rollback'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
      {rollback.approve.isSuccess ? (
        <p role="status" className="text-status-healthy">
          Rollback approved. Sentinel is dispatching the rollback workflow.
        </p>
      ) : null}
    </div>
  )
}
