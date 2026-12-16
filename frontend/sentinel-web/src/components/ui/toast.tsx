import { X } from 'lucide-react'
import { useEffect, type ReactNode } from 'react'
import { cn } from '@/lib/utils'

interface ToastProps {
  children: ReactNode
  onDismiss: () => void
  /** Milliseconds before it hides itself. */
  duration?: number
  className?: string
}

/**
 * A short notice that slides in at the top of the screen and leaves on its own. Polite live region,
 * so screen readers announce it without interrupting; the close button lets anyone dismiss it early.
 */
export function Toast({ children, onDismiss, duration = 5000, className }: ToastProps) {
  useEffect(() => {
    const timer = window.setTimeout(onDismiss, duration)
    return () => window.clearTimeout(timer)
  }, [onDismiss, duration])

  return (
    <div className="pointer-events-none fixed inset-x-0 top-4 z-50 flex justify-center px-4">
      <div
        role="status"
        aria-live="polite"
        className={cn(
          'toast-enter pointer-events-auto flex items-center gap-3 rounded-lg border border-border bg-popover px-4 py-3 text-sm text-popover-foreground shadow-lg',
          className,
        )}
      >
        <span>{children}</span>
        <button
          type="button"
          onClick={onDismiss}
          aria-label="Dismiss notification"
          className="rounded-sm text-muted-foreground hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <X className="size-4" aria-hidden="true" />
        </button>
      </div>
    </div>
  )
}
