import { ShieldCheck } from 'lucide-react'
import type { ReactNode } from 'react'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import ShiftToggle from '@/theme/ShiftToggle'

/** Text inputs on the sign-in and sign-up cards. */
export const authInputClass =
  'h-9 w-full rounded-md border border-input bg-transparent px-3 text-sm text-foreground shadow-xs outline-none ' +
  'focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 ' +
  'aria-invalid:border-destructive aria-invalid:ring-destructive/20'

/**
 * The frame shared by the sign-in and sign-up screens: the app background, the light/dark toggle,
 * and one centred card that glows while the pointer or focus is on it.
 */
export function AuthShell({
  title,
  overlay,
  footer,
  children,
}: {
  title: string
  /** Rendered outside the card, e.g. a toast. */
  overlay?: ReactNode
  /** Under the form, e.g. the link to the other screen. */
  footer?: ReactNode
  children: ReactNode
}) {
  return (
    <main className="relative flex min-h-screen items-center justify-center p-6 text-foreground">
      {overlay}
      <div className="absolute right-4 top-4">
        <ShiftToggle />
      </div>
      <Card tone="none" className="card-glow w-full max-w-sm">
        <CardHeader>
          <div className="mb-2 flex items-center gap-2.5">
            <span className="flex size-8 items-center justify-center rounded-md bg-primary text-shift-accent dark:bg-accent">
              <ShieldCheck className="size-4.5" aria-hidden="true" />
            </span>
            <span className="text-sm font-semibold tracking-wide">Sentinel</span>
          </div>
          <CardTitle className="text-xl">
            <h1>{title}</h1>
          </CardTitle>
        </CardHeader>
        <CardContent>
          {children}
          {footer ? <p className="mt-4 text-center text-sm text-muted-foreground">{footer}</p> : null}
        </CardContent>
      </Card>
    </main>
  )
}

/** A form-level error inside the card. */
export function FormAlert({ children }: { children: ReactNode }) {
  return (
    <p role="alert" className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive">
      {children}
    </p>
  )
}
