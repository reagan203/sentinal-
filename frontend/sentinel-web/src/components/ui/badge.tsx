import type { ComponentProps } from 'react'
import { Slot } from '@radix-ui/react-slot'
import { cva, type VariantProps } from 'class-variance-authority'
import { cn } from '@/lib/utils'

const badgeVariants = cva(
  'inline-flex w-fit items-center gap-1.5 whitespace-nowrap rounded-md border px-2 py-0.5 text-xs font-medium [&_svg]:pointer-events-none [&_svg]:size-3',
  {
    variants: {
      variant: {
        default: 'border-transparent bg-primary text-primary-foreground',
        secondary: 'border-transparent bg-secondary text-secondary-foreground',
        outline: 'text-foreground',
        destructive:
          'border-transparent bg-destructive text-destructive-foreground',
        healthy: 'border-status-healthy/30 bg-status-healthy/10 text-status-healthy',
        // A 5% tint: at 10% the day-shift amber text (#b45309) falls to 4.39:1, under WCAG AA (UI-09 axe).
        degraded: 'border-status-degraded/30 bg-status-degraded/5 text-status-degraded',
        critical: 'border-status-critical/30 bg-status-critical/10 text-status-critical',
      },
    },
    defaultVariants: {
      variant: 'default',
    },
  },
)

export type BadgeProps = ComponentProps<'span'> &
  VariantProps<typeof badgeVariants> & {
    asChild?: boolean
  }

function Badge({ className, variant, asChild = false, ...props }: BadgeProps) {
  const Comp = asChild ? Slot : 'span'
  return <Comp className={cn(badgeVariants({ variant }), className)} {...props} />
}

export { Badge }
