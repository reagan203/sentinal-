import { useLocation } from 'react-router'
import { activeSection } from '../../app/navigation'
import { useAuth } from '@/auth/auth-context'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'

export default function TopBar() {
  const { pathname } = useLocation()
  const current = activeSection(pathname)
  const { user, signOut } = useAuth()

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
      {user && (
        <div className="flex min-w-0 items-center gap-3">
          <div className="hidden min-w-0 text-right sm:block">
            <p className="truncate text-sm text-foreground">{user.name}</p>
            <p className="truncate text-xs text-muted-foreground">{user.email}</p>
          </div>
          <Badge variant="outline" aria-label={`Role: ${user.role}`}>
            {user.role}
          </Badge>
          {/* No logout endpoint exists (docs/components/auth.md); signing out drops the token here. */}
          <Button variant="outline" size="sm" onClick={signOut}>
            Sign out
          </Button>
        </div>
      )}
    </header>
  )
}
