import { Eye, EyeOff } from 'lucide-react'
import type { ComponentProps } from 'react'
import { cn } from '@/lib/utils'

interface PasswordInputProps extends Omit<ComponentProps<'input'>, 'type'> {
  /** Whether the password is shown as plain text. Controlled, so a form can hide it again. */
  shown: boolean
  onShownChange: (shown: boolean) => void
}

/** A password field with an eye button that shows or hides what was typed. */
export function PasswordInput({ shown, onShownChange, className, id, ...props }: PasswordInputProps) {
  return (
    <div className="relative">
      <input id={id} type={shown ? 'text' : 'password'} className={cn(className, 'pr-10')} {...props} />
      <button
        type="button"
        onClick={() => onShownChange(!shown)}
        aria-label={shown ? 'Hide password' : 'Show password'}
        aria-pressed={shown}
        aria-controls={id}
        className="absolute inset-y-0 right-0 flex w-9 items-center justify-center rounded-r-md text-muted-foreground hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {shown ? <EyeOff className="size-4" aria-hidden="true" /> : <Eye className="size-4" aria-hidden="true" />}
      </button>
    </div>
  )
}
