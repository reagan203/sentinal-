interface PlaceholderPanelProps {
  /** What will eventually render here, and the task that delivers it. */
  children: string
}

export default function PlaceholderPanel({ children }: PlaceholderPanelProps) {
  return (
    <div className="rounded-lg border border-dashed border-border bg-card/40 p-8 text-sm text-muted-foreground">
      {children}
    </div>
  )
}
