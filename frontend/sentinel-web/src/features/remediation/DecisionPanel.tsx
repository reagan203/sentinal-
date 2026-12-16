import { CheckCircle2, XCircle } from 'lucide-react'
import { useId, useRef, useState, type FormEvent } from 'react'
import type { Remediation } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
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
import { decisionErrorMessage, isDecided, type DecisionRules } from './decision'
import { useRemediationDecision } from './use-decision'

const REASON_MAX = 2000

const statusText: Partial<Record<Remediation['status'], string>> = {
  Approved: 'Approved',
  Rejected: 'Rejected',
  PullRequestOpened: 'Approved, pull request opened',
  Superseded: 'Superseded by a newer attempt',
}

interface DecisionPanelProps {
  remediation: Remediation
  rules: DecisionRules
}

/** Approve and Reject for Approvers; Viewers see why there is nothing to press (UI-T21). */
export default function DecisionPanel({ remediation, rules }: DecisionPanelProps) {
  if (isDecided(remediation.status)) {
    return (
      <p className="flex flex-wrap items-center gap-2 text-sm">
        Decision recorded:
        <Badge variant={remediation.status === 'Rejected' || remediation.status === 'Superseded' ? 'outline' : 'healthy'}>
          {statusText[remediation.status]}
        </Badge>
      </p>
    )
  }
  return (
    <ApproverOnly
      fallback={
        <p className="text-sm text-muted-foreground">
          Read-only access. Approving and rejecting a fix need the Approver role.
        </p>
      }
    >
      <ApproverControls remediation={remediation} rules={rules} />
    </ApproverOnly>
  )
}

function ApproverControls({ remediation, rules }: DecisionPanelProps) {
  const decision = useRemediationDecision(remediation.id)
  const [rejectOpen, setRejectOpen] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)
  const approveHelpId = useId()

  const approveBlocked = rules.approveBlockers.length > 0
  const rejectBlocked = rules.rejectBlockers.length > 0
  // A recorded decision is final; the page still shows the old status until the worker has acted on it.
  const recorded = decision.approve.isSuccess || decision.reject.isSuccess
  const approveError = decision.approve.error

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Decision">
        <Button
          onClick={() => {
            setNotice(null)
            decision.submitApprove()
          }}
          disabled={approveBlocked || recorded || decision.busy}
          aria-describedby={approveBlocked && !recorded ? approveHelpId : undefined}
          aria-busy={decision.approve.isPending || undefined}
        >
          <CheckCircle2 aria-hidden="true" />
          {decision.approve.isPending ? 'Approving…' : 'Approve'}
        </Button>
        <Dialog
          open={rejectOpen}
          onOpenChange={(next) => {
            // Nothing closes the dialog while the rejection is being sent.
            if (!next && decision.reject.isPending) return
            if (next) setNotice(null)
            else decision.reject.reset()
            setRejectOpen(next)
          }}
        >
          <DialogTrigger asChild>
            <Button variant="outline" disabled={rejectBlocked || recorded || decision.busy}>
              <XCircle aria-hidden="true" />
              Reject
            </Button>
          </DialogTrigger>
          <RejectDialogContent
            decision={decision}
            onCancel={() => setRejectOpen(false)}
            onRejected={() => {
              setRejectOpen(false)
              setNotice('Rejection recorded.')
            }}
          />
        </Dialog>
      </div>

      {approveBlocked && !recorded ? (
        <div id={approveHelpId} className="text-sm text-muted-foreground">
          <p>Approve is unavailable:</p>
          <ul className="mt-1 list-disc space-y-0.5 pl-5">
            {rules.approveBlockers.map((reason) => (
              <li key={reason}>{reason}</li>
            ))}
          </ul>
        </div>
      ) : null}

      {approveError ? (
        <p role="alert" className="text-sm text-status-critical">
          {decisionErrorMessage(approveError, 'approve')}
        </p>
      ) : null}
      {decision.approve.isSuccess ? (
        <p role="status" className="text-sm text-status-healthy">
          Approval recorded.
        </p>
      ) : null}
      {notice ? (
        <p role="status" className="text-sm">
          {notice}
        </p>
      ) : null}
    </div>
  )
}

/** The reject form. It unmounts when the dialog closes, so every opening starts empty. */
function RejectDialogContent({
  decision,
  onCancel,
  onRejected,
}: {
  decision: ReturnType<typeof useRemediationDecision>
  onCancel: () => void
  onRejected: () => void
}) {
  const [reason, setReason] = useState('')
  const [missing, setMissing] = useState(false)
  const textarea = useRef<HTMLTextAreaElement>(null)
  const errorId = useId()
  const pending = decision.reject.isPending
  const serverError = decision.reject.error

  // A 400 belongs to the reason field; anything else is about the request as a whole.
  const fieldError = missing
    ? 'Enter a reason for rejecting this fix.'
    : serverError instanceof ApiError && serverError.status === 400
      ? decisionErrorMessage(serverError, 'reject')
      : null
  const requestError = serverError && !(serverError instanceof ApiError && serverError.status === 400)
    ? decisionErrorMessage(serverError, 'reject')
    : null

  function submit(event: FormEvent) {
    event.preventDefault()
    const trimmed = reason.trim()
    if (trimmed.length === 0) {
      setMissing(true)
      textarea.current?.focus()
      return
    }
    setMissing(false)
    decision.submitReject(trimmed, onRejected)
  }

  const holdWhilePending = (event: Event) => {
    if (pending) event.preventDefault()
  }

  return (
    <DialogContent
      showCloseButton={!pending}
      onOpenAutoFocus={(event) => {
        event.preventDefault()
        textarea.current?.focus()
      }}
      onEscapeKeyDown={holdWhilePending}
      onInteractOutside={holdWhilePending}
    >
      <DialogHeader>
        <DialogTitle>Reject this fix</DialogTitle>
        <DialogDescription>
          Sentinel records the reason with your decision and can use it for another attempt.
        </DialogDescription>
      </DialogHeader>
      <form onSubmit={submit} noValidate className="space-y-4">
        <div className="space-y-1.5">
          <label htmlFor={`${errorId}-reason`} className="text-sm font-medium">
            Reason for rejecting
          </label>
          <textarea
            id={`${errorId}-reason`}
            ref={textarea}
            value={reason}
            onChange={(event) => {
              setReason(event.target.value)
              if (missing && event.target.value.trim()) setMissing(false)
            }}
            maxLength={REASON_MAX}
            rows={4}
            required
            aria-invalid={fieldError ? true : undefined}
            aria-describedby={fieldError ? errorId : undefined}
            disabled={pending}
            className="w-full rounded-md border bg-background px-3 py-2 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring aria-invalid:border-status-critical"
          />
          {fieldError ? (
            <p id={errorId} role="alert" className="text-sm text-status-critical">
              {fieldError}
            </p>
          ) : null}
        </div>
        {requestError ? (
          <p role="alert" className="text-sm text-status-critical">
            {requestError}
          </p>
        ) : null}
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onCancel} disabled={pending}>
            Cancel
          </Button>
          <Button type="submit" variant="destructive" disabled={pending} aria-busy={pending || undefined}>
            {pending ? 'Rejecting…' : 'Reject fix'}
          </Button>
        </DialogFooter>
      </form>
    </DialogContent>
  )
}
