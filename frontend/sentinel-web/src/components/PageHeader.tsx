import type { ReactNode } from 'react'

interface PageHeaderProps {
  title: string
  description: string
  /** Optional metadata rendered under the description (e.g. an id badge). */
  children?: ReactNode
}

export default function PageHeader({ title, description, children }: PageHeaderProps) {
  return (
    <header className="mb-6">
      <h1 className="text-2xl font-semibold tracking-tight text-foreground">{title}</h1>
      <p className="mt-1 max-w-2xl text-sm text-muted-foreground">{description}</p>
      {children ? <div className="mt-3">{children}</div> : null}
    </header>
  )
}
