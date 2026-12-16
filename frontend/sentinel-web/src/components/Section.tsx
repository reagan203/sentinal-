import type { ReactNode } from 'react'
import { Card, CardContent, CardHeader, CardTitle, type CardTone } from '@/components/ui/card'

/** The colour of a section's icon. */
export const sectionIconClass = 'size-4 text-shift-accent'

/** A card whose title is a real h2, so the page has a heading outline under its h1. */
export default function Section({
  title,
  icon,
  tone = 'neutral',
  children,
  className,
}: {
  title: string
  icon: ReactNode
  tone?: CardTone
  children: ReactNode
  className?: string
}) {
  return (
    <Card tone={tone} className={className}>
      <CardHeader>
        <CardTitle>
          <h2 className="flex items-center gap-2 text-base">
            {icon}
            {title}
          </h2>
        </CardTitle>
      </CardHeader>
      <CardContent>{children}</CardContent>
    </Card>
  )
}
