import { Menu } from 'lucide-react'
import { Button } from '@/components/ui/button'
import SentinelBadge from './SentinelBadge'
import { SIDEBAR_ID, useSidebar } from './sidebar-context'

/**
 * Mobile only: the button that opens the navigation drawer. On desktop the sidebar rail is always
 * there, and appearance settings live in the account menu, so no top bar is needed.
 */
export default function TopBar() {
  const { mobileOpen, setMobileOpen } = useSidebar()

  return (
    <header className="flex items-center gap-3 border-b border-border bg-background/80 px-4 py-2 backdrop-blur md:hidden">
      <Button
        variant="outline"
        size="icon"
        className="shrink-0"
        aria-label="Open navigation"
        aria-controls={SIDEBAR_ID}
        aria-expanded={mobileOpen}
        onClick={() => setMobileOpen(true)}
      >
        <Menu aria-hidden="true" />
      </Button>
      <SentinelBadge />
    </header>
  )
}
