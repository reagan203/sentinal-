import type { FormEvent, ReactNode } from 'react'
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

/** A form in a dialog: nothing closes it while the request runs, and every opening starts empty. */
export default function FormDialog({
  trigger,
  title,
  description,
  submitLabel,
  pendingLabel,
  destructive = false,
  open,
  onOpenChange,
  pending,
  error,
  onSubmit,
  children,
}: {
  trigger: ReactNode
  title: string
  description: ReactNode
  submitLabel: string
  pendingLabel: string
  destructive?: boolean
  open: boolean
  onOpenChange: (open: boolean) => void
  pending: boolean
  /** A problem with the request as a whole; field errors belong to the fields. */
  error?: string | null
  onSubmit: (form: FormData) => void
  children?: ReactNode
}) {
  const submit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (!pending) onSubmit(new FormData(event.currentTarget))
  }
  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!pending) onOpenChange(next)
      }}
    >
      <DialogTrigger asChild>{trigger}</DialogTrigger>
      <DialogContent showCloseButton={!pending} className="max-h-[90dvh] overflow-y-auto">
        <form noValidate onSubmit={submit} className="grid gap-4" aria-busy={pending}>
          <DialogHeader>
            <DialogTitle>{title}</DialogTitle>
            <DialogDescription>{description}</DialogDescription>
          </DialogHeader>
          {children}
          {error ? (
            <p role="alert" className="text-sm text-status-critical">
              {error}
            </p>
          ) : null}
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)} disabled={pending}>
              Cancel
            </Button>
            <Button type="submit" variant={destructive ? 'destructive' : 'default'} disabled={pending} aria-busy={pending || undefined}>
              {pending ? pendingLabel : submitLabel}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
