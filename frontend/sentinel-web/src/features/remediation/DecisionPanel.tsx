import { CheckCircle2, XCircle } from 'lucide-react'
import { useId, useState } from 'react'
import { approveRequestCommentMax as COMMENT_MAX, type Remediation } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
import { Badge } from '@/components/ui/badge'
import Field, { fieldClass } from '@/components/Field'
import RejectDialogContent from '@/components/RejectDialogContent'
import { Button } from '@/components/ui/button'
import { Dialog, DialogTrigger } from '@/components/ui/dialog'
import { decisionErrorMessage, isDecided, type DecisionRules } from './decision'
import { useRemediationDecision } from './use-decision'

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
  const [comment, setComment] = useState('')
  const approveHelpId = useId()

  const approveBlocked = rules.approveBlockers.length > 0
  const rejectBlocked = rules.rejectBlockers.length > 0
  // A recorded decision is final; the page still shows the old status until the worker has acted on it.
  const recorded = decision.approve.isSuccess || decision.reject.isSuccess
  const approveError = decision.approve.error
  const rejectError = decision.reject.error
  // A 400 belongs to the reason field; anything else is about the request as a whole.
  const reasonRejected = rejectError instanceof ApiError && rejectError.status === 400
  const rejectMessage = rejectError ? decisionErrorMessage(rejectError, 'reject') : null

  return (
    <div className="space-y-3">
      {approveBlocked || recorded ? null : (
        <div className="max-w-xl">
          <Field label="Comment (optional)" hint="Stored with your approval.">
            {(props) => (
              <textarea
                {...props}
                rows={2}
                maxLength={COMMENT_MAX}
                value={comment}
                disabled={decision.busy}
                onChange={(event) => setComment(event.target.value)}
                className={`${fieldClass} py-2`}
              />
            )}
          </Field>
        </div>
      )}
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Decision">
        <Button
          onClick={() => {
            setNotice(null)
            decision.submitApprove(comment.trim())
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
            what="this fix"
            title="Reject this fix"
            description="Sentinel records the reason with your decision and can use it for another attempt."
            submitLabel="Reject fix"
            pending={decision.reject.isPending}
            fieldError={reasonRejected ? rejectMessage : null}
            requestError={reasonRejected ? null : rejectMessage}
            onCancel={() => setRejectOpen(false)}
            onSubmit={(reason) =>
              decision.submitReject(reason, () => {
                setRejectOpen(false)
                setNotice('Rejection recorded.')
              })
            }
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
