import { Link, useLocation } from 'react-router'
import { activeSection } from '../../app/navigation'
import { Button } from '@/components/ui/button'

export default function TopBar() {
  const { pathname } = useLocation()
  const current = activeSection(pathname)

  return (
    <header className="flex items-center justify-between gap-4 border-b border-border bg-background/80 px-6 py-3 backdrop-blur">
      <div className="min-w-0">
        <p className="truncate text-sm font-medium text-foreground">
          {current?.label ?? 'Sentinel'}
        </p>
        <p className="truncate text-xs text-muted-foreground">
          {current?.description ?? 'Autonomous AI SRE'}
        </p>
      </div>
      <Button asChild variant="outline" size="sm">
        <Link to="/login">Sign in</Link>
      </Button>
    </header>
  )
}
