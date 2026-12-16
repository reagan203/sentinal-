import { useId, useRef, useState, type FormEvent } from 'react'
import { rejectRequestReasonMax as REASON_MAX, rejectRequestReasonMin as REASON_MIN } from '@/api/generated/model'
import { Button } from '@/components/ui/button'
import { DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'

/**
 * Asks for the reason behind a rejection (a fix or a rollback). It unmounts when the dialog closes, so
 * every opening starts empty.
 */
export default function RejectDialogContent({
  what,
  title,
  description,
  submitLabel,
  pending,
  fieldError: serverFieldError,
  requestError,
  onSubmit,
  onCancel,
}: {
  /** "this fix" or "this rollback", for the messages. */
  what: string
  title: string
  description: string
  submitLabel: string
  pending: boolean
  fieldError?: string | null
  requestError?: string | null
  onSubmit: (reason: string) => void
  onCancel: () => void
}) {
  const [reason, setReason] = useState('')
  const [problem, setProblem] = useState<string | null>(null)
  const textarea = useRef<HTMLTextAreaElement>(null)
  const errorId = useId()
  const fieldError = problem ?? serverFieldError ?? null

  function submit(event: FormEvent) {
    event.preventDefault()
    const trimmed = reason.trim()
    const invalid =
      trimmed.length === 0
        ? `Enter a reason for rejecting ${what}.`
        : trimmed.length < REASON_MIN
          ? `Give a reason of at least ${REASON_MIN} characters.`
          : null
    setProblem(invalid)
    if (invalid) textarea.current?.focus()
    else onSubmit(trimmed)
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
        <DialogTitle>{title}</DialogTitle>
        <DialogDescription>{description}</DialogDescription>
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
              setProblem(null)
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
            {pending ? 'Rejecting…' : submitLabel}
          </Button>
        </DialogFooter>
      </form>
    </DialogContent>
  )
}
