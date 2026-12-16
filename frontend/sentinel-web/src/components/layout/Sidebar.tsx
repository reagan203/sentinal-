import { useRef } from 'react'
import { Link, useLocation } from 'react-router'
import { isSectionActive, navItems } from '../../app/navigation'
import { preloadScreen } from '../../app/screens'
import { useAuth } from '@/auth/auth-context'
import { Separator } from '@/components/ui/separator'
import { cn } from '@/lib/utils'
import AccountMenu from './AccountMenu'
import SentinelBadge from './SentinelBadge'
import { SIDEBAR_ID, useSidebar } from './sidebar-context'

/**
 * Desktop: an icon rail that expands over the page on hover or focus, and closes on a click
 * elsewhere, Esc or Ctrl+B. Mobile: a drawer opened from the top bar. The profile at the bottom
 * opens the account menu (role, email, appearance, Sign out).
 */
export default function Sidebar() {
  const { pathname } = useLocation()
  const { user, signOut } = useAuth()
  const { expanded, setExpanded, mobileOpen, setMobileOpen } = useSidebar()
  // Labels hide only on the desktop rail; the mobile drawer always shows them.
  const hideOnRail = expanded ? '' : 'md:sr-only'
  // After a tab is chosen the pointer is still over the rail, and the click focused the link.
  // Ignore hover and focus until the pointer leaves, so the sidebar stays closed on the new page.
  const dismissed = useRef(false)
  const open = () => {
    if (!dismissed.current) setExpanded(true)
  }
  const closeAfterNavigating = () => {
    dismissed.current = true
    setExpanded(false)
    setMobileOpen(false)
  }

  return (
    <>
      {mobileOpen ? (
        <button
          type="button"
          aria-label="Close navigation"
          className="fixed inset-0 z-30 bg-foreground/30 md:hidden"
          onClick={() => setMobileOpen(false)}
        />
      ) : null}
      {/* Holds the rail's width in the layout so the expanded sidebar overlays the page. */}
      <div aria-hidden="true" className="hidden w-16 shrink-0 md:block" />
      <aside
        id={SIDEBAR_ID}
        aria-label="Primary"
        data-expanded={expanded}
        onMouseEnter={open}
        onMouseLeave={() => {
          dismissed.current = false
          // Moving the pointer off the sidebar collapses it, unless the account menu (a portal
          // beside the sidebar) is open and the pointer went into it.
          if (!document.querySelector('[role="menu"][data-state="open"]')) setExpanded(false)
        }}
        onFocus={open}
        onKeyDown={() => {
          // Keyboard users never trigger onMouseLeave; any key re-arms focus-to-expand.
          dismissed.current = false
        }}
        className={cn(
          'fixed inset-y-0 left-0 z-40 flex w-64 flex-col border-r border-border bg-card',
          'motion-safe:transition-[width,translate,box-shadow] motion-safe:duration-200 motion-safe:ease-out',
          'md:translate-x-0',
          mobileOpen ? 'translate-x-0 shadow-xl' : '-translate-x-full',
          expanded ? 'md:w-64 md:shadow-xl' : 'md:w-16',
        )}
      >
        <div className={cn('flex items-center gap-2.5 px-4 py-4', !expanded && 'md:justify-center md:px-0')}>
          <SentinelBadge />
          <p className={cn('text-sm font-semibold tracking-wide text-foreground day:font-bold day:text-badge-ink', hideOnRail)}>
            Sentinel
          </p>
        </div>
        <Separator />
        <nav className="flex-1 overflow-y-auto overflow-x-hidden px-3 py-3">
          <ul className="flex flex-col gap-1">
            {navItems.map((item) => {
              const active = isSectionActive(pathname, item.section)
              return (
                <li key={item.section}>
                  <Link
                    to={item.to}
                    onClick={closeAfterNavigating}
                    onPointerEnter={() => preloadScreen(item.to)}
                    onFocus={() => preloadScreen(item.to)}
                    aria-current={active ? 'page' : undefined}
                    title={expanded ? undefined : item.label}
                    className={cn(
                      'group relative flex items-center gap-3 whitespace-nowrap rounded-md px-2 py-1.5 text-sm transition-colors',
                      !expanded && 'md:justify-center md:px-0',
                      active
                        ? 'bg-accent font-medium text-foreground before:absolute before:inset-y-1.5 before:left-0 before:w-[3px] before:rounded-full before:bg-shift-accent'
                        : 'text-muted-foreground hover:bg-accent/60 hover:text-foreground',
                    )}
                  >
                    <span
                      className={cn(
                        'flex size-8 shrink-0 items-center justify-center rounded-md transition-colors',
                        active
                          ? 'bg-primary text-primary-foreground shadow-sm'
                          : 'group-hover:bg-primary group-hover:text-primary-foreground',
                      )}
                    >
                      <item.icon className="size-4" aria-hidden="true" />
                    </span>
                    <span className={hideOnRail}>{item.label}</span>
                  </Link>
                </li>
              )
            })}
          </ul>
        </nav>
        {user ? (
          <>
            <Separator />
            <div className="p-3">
              <AccountMenu user={user} onSignOut={signOut} compact={!expanded} inDrawer={mobileOpen} />
            </div>
          </>
        ) : null}
      </aside>
    </>
  )
}
