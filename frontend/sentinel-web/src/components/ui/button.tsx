import type { ComponentProps } from 'react'
import { Slot } from '@radix-ui/react-slot'
import { cva, type VariantProps } from 'class-variance-authority'
import { cn } from '@/lib/utils'

const buttonVariants = cva(
  "inline-flex items-center justify-center gap-2 whitespace-nowrap rounded-md text-sm font-medium transition-[color,background-color,border-color,box-shadow,transform] duration-150 ease-out motion-safe:active:scale-[0.98] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 focus-visible:ring-offset-background disabled:pointer-events-none disabled:opacity-50 [&_svg]:pointer-events-none [&_svg]:size-4 [&_svg]:shrink-0",
  {
    variants: {
      variant: {
        // Day shift glows say what the button does: gold for the main action, red for destructive.
        default:
          // Night: a 90% primary under light text measured 4.48:1 (axe, UI-10), so hover keeps the
          // full colour and adds a ring instead.
          'bg-primary text-primary-foreground hover:bg-primary/90 dark:hover:bg-primary dark:hover:ring-2 dark:hover:ring-primary-foreground/40 day:shadow-sm day:hover:shadow-[0_0_0_1px_var(--badge-gold),0_6px_18px_-8px_var(--badge-gold)] day:focus-visible:ring-badge-gold',
        destructive:
          'bg-destructive text-destructive-foreground hover:bg-destructive/90 day:shadow-sm day:hover:shadow-[0_6px_18px_-8px_var(--destructive)]',
        outline:
          'border border-input bg-background hover:bg-accent hover:text-accent-foreground day:border-foreground/25 day:hover:border-primary/60 day:hover:shadow-[0_4px_14px_-8px_var(--primary)]',
        secondary: 'bg-secondary text-secondary-foreground hover:bg-secondary/80',
        ghost: 'hover:bg-accent hover:text-accent-foreground',
        link: 'text-primary underline-offset-4 hover:underline',
      },
      size: {
        default: 'h-9 px-4 py-2',
        sm: 'h-8 rounded-md px-3 text-xs',
        lg: 'h-10 rounded-md px-6',
        icon: 'size-9',
      },
    },
    defaultVariants: {
      variant: 'default',
      size: 'default',
    },
  },
)

export type ButtonProps = ComponentProps<'button'> &
  VariantProps<typeof buttonVariants> & {
    asChild?: boolean
  }

function Button({ className, variant, size, asChild = false, ...props }: ButtonProps) {
  const Comp = asChild ? Slot : 'button'
  return <Comp className={cn(buttonVariants({ variant, size, className }))} {...props} />
}

export { Button }
