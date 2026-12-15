import { ApproverOnly } from './guards'
import { Button } from '@/components/ui/button'

type Action = 'approve' | 'reject' | 'rollback'

const LABELS: Record<Action, string> = {
  approve: 'Approve',
  reject: 'Reject',
  rollback: 'Roll back',
}

/**
 * Role-gated slot for approve, reject and rollback (UI-06). Approvers see the buttons; Viewers
 * never get them in the DOM (UI-T21). The buttons stay disabled until the screens that call the
 * API are built (UI-08 remediation, UI-09 deployments), which pass `onAction` and `disabled`.
 */
export function ApprovalActions({
  actions,
  onAction,
  disabled = !onAction,
  pendingNote,
}: {
  actions: readonly Action[]
  onAction?: (action: Action) => void
  disabled?: boolean
  pendingNote?: string
}) {
  return (
    <ApproverOnly
      fallback={
        <p className="text-sm text-muted-foreground">
          Read-only access. Approving, rejecting and rolling back need the Approver role.
        </p>
      }
    >
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Approval actions">
        {actions.map((action) => (
          <Button
            key={action}
            size="sm"
            variant={action === 'approve' ? 'default' : action === 'reject' ? 'outline' : 'destructive'}
            disabled={disabled}
            onClick={() => onAction?.(action)}
          >
            {LABELS[action]}
          </Button>
        ))}
        {pendingNote && <span className="text-xs text-muted-foreground">{pendingNote}</span>}
      </div>
    </ApproverOnly>
  )
}
