import type { ReactNode } from 'react'

interface PageHeaderProps {
  title: string
  /** Optional one-line description. Screens keep wording to a minimum, so most omit it. */
  description?: string
  /** Optional status shown beside the title (e.g. the live dot or an id badge). */
  children?: ReactNode
}

export default function PageHeader({ title, description, children }: PageHeaderProps) {
  return (
    <header className="mb-6">
      {/* The rule spans the title exactly: the heading sizes to its text. */}
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
        <h1 className="inline-block border-b-2 border-shift-accent pb-1 text-2xl font-semibold tracking-tight text-foreground day:font-bold day:text-badge-ink">
          {title}
        </h1>
        {/* Small status beside the title (live dot, mock tag, id badge). */}
        {children}
      </div>
      {description ? <p className="mt-2 max-w-2xl text-sm text-muted-foreground">{description}</p> : null}
    </header>
  )
}
