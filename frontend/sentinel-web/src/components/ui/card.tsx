import type { ComponentProps } from 'react'
import { cn } from '@/lib/utils'

/**
 * What a card represents, which sets its day-shift hover glow (UI-07). 'none' for static
 * containers such as the login form. Night watch keeps its own look.
 */
export type CardTone = 'neutral' | 'critical' | 'degraded' | 'healthy' | 'agent' | 'action' | 'none'

const toneClass: Record<CardTone, string> = {
  neutral: 'glow',
  critical: 'glow glow-critical',
  degraded: 'glow glow-degraded',
  healthy: 'glow glow-healthy',
  agent: 'glow glow-agent',
  /** Needs the user's decision, e.g. awaiting approval. */
  action: 'glow glow-gold',
  none: '',
}

function Card({ className, tone = 'neutral', ...props }: ComponentProps<'div'> & { tone?: CardTone }) {
  return (
    <div
      data-tone={tone}
      className={cn('rounded-lg border bg-card text-card-foreground', toneClass[tone], className)}
      {...props}
    />
  )
}

function CardHeader({ className, ...props }: ComponentProps<'div'>) {
  return <div className={cn('flex flex-col gap-1.5 p-6', className)} {...props} />
}

/** A card's title; pass `as` to make it a heading where it starts a section of the page. */
function CardTitle({ className, as: Tag = 'div', ...props }: ComponentProps<'div'> & { as?: 'div' | 'h2' | 'h3' | 'h4' }) {
  return <Tag className={cn('font-semibold leading-none tracking-tight', className)} {...props} />
}

function CardDescription({ className, ...props }: ComponentProps<'div'>) {
  return <div className={cn('text-sm text-muted-foreground', className)} {...props} />
}

function CardContent({ className, ...props }: ComponentProps<'div'>) {
  return <div className={cn('p-6 pt-0', className)} {...props} />
}

function CardFooter({ className, ...props }: ComponentProps<'div'>) {
  return <div className={cn('flex items-center p-6 pt-0', className)} {...props} />
}

export { Card, CardHeader, CardTitle, CardDescription, CardContent, CardFooter }
