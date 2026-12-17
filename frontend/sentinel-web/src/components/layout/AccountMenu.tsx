import { Check, Clock, KeyRound, LogOut, Moon, RotateCcw, Server, SlidersHorizontal, Sun, Users } from 'lucide-react'
import { Link } from 'react-router'
import type { User } from '@/api/generated/model/user.zod'
import { preloadScreen } from '@/app/screens'
import { canApprove } from '@/auth/roles'
import { Badge } from '@/components/ui/badge'
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import { screens } from '@/lib/precinct'
import { cn } from '@/lib/utils'
import { DEFAULT_PALETTE, palettes } from '@/theme/palettes'
import { useTheme } from '@/theme/theme-context'

function initials(name: string): string {
  return name
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase())
    .join('')
}

const roleNotes: Record<User['role'], string> = {
  Approver: 'Can approve fixes and rollbacks',
  Viewer: 'Read-only access',
}

const groups = ['Classic', 'Cyberpunk'] as const

/** Keeps the menu open when choosing appearance settings, so several can be tried in a row. */
const stayOpen = (event: Event) => event.preventDefault()

interface AccountMenuProps {
  user: User
  onSignOut: () => void
  /** Rail collapsed: show only the avatar (labels stay for screen readers). */
  compact: boolean
  /** In the mobile drawer there is no room to the right, so the menu opens upwards instead. */
  inDrawer?: boolean
}

/**
 * The profile at the bottom of the sidebar. Opening it shows who is signed in, their role and email,
 * the appearance settings (light/dark, follow the clock, palette), the account pages and Sign out.
 */
export default function AccountMenu({ user, onSignOut, compact, inDrawer = false }: AccountMenuProps) {
  const { shift, mode, setMode, palette: selected, setPalette } = useTheme()
  const dark = shift === 'night'
  const hideOnRail = compact ? 'md:sr-only' : ''

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        {/* Named by its content (WCAG 2.5.3, label in name): the visible name and role are part of
            the accessible name, so a voice-control user can say what they see. */}
        <button
          type="button"
          className={cn(
            'flex w-full items-center gap-3 rounded-md px-2 py-1.5 text-left transition-colors hover:bg-accent/60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring data-[state=open]:bg-accent',
            compact && 'md:justify-center md:px-0',
          )}
        >
          <span
            aria-hidden="true"
            className="flex size-8 shrink-0 items-center justify-center rounded-full bg-primary text-xs font-semibold text-primary-foreground"
          >
            {initials(user.name)}
          </span>
          <span className="sr-only">Account menu,</span>{' '}
          <span className={cn('min-w-0 flex-1', hideOnRail)}>
            <span className="block truncate text-sm font-medium text-foreground">{user.name}</span>{' '}
            <span className="block truncate text-xs text-muted-foreground">{user.role}</span>
          </span>
        </button>
      </DropdownMenuTrigger>

      <DropdownMenuContent
        side={inDrawer ? 'top' : 'right'}
        align="end"
        sideOffset={10}
        collisionPadding={8}
        // Never wider or taller than the screen; scroll inside on short phones.
        className="max-h-[var(--radix-dropdown-menu-content-available-height)] w-[min(18rem,calc(100vw-1rem))] overflow-y-auto p-0"
      >
        <div className="flex items-center gap-3 p-3">
          <span className="flex size-10 shrink-0 items-center justify-center rounded-full bg-primary text-sm font-semibold text-primary-foreground">
            {initials(user.name)}
          </span>
          <div className="min-w-0 flex-1">
            <p className="truncate text-sm font-semibold">{user.name}</p>
            <p className="truncate text-xs text-muted-foreground">{user.email}</p>
          </div>
        </div>
        <div className="flex items-center justify-between gap-2 px-3 pb-3">
          <Badge variant="outline" className="day:border-badge-gold/60 day:bg-badge-ink day:text-badge-gold">
            {user.role}
          </Badge>
          <span className="text-xs text-muted-foreground">{roleNotes[user.role]}</span>
        </div>

        <DropdownMenuSeparator className="mx-0 my-0" />
        <div className="p-1">
          <DropdownMenuItem onSelect={(event) => { stayOpen(event); setMode(dark ? 'day' : 'night') }}>
            {dark ? <Moon aria-hidden="true" className="text-shift-accent" /> : <Sun aria-hidden="true" className="text-shift-accent" />}
            <span className="flex-1">Dark mode</span>
            <span
              role="switch"
              aria-checked={dark}
              aria-label="Dark mode"
              className={cn(
                'relative h-5 w-9 shrink-0 rounded-full transition-colors',
                dark ? 'bg-primary' : 'bg-muted-foreground/30',
              )}
            >
              <span
                className={cn(
                  'absolute top-0.5 size-4 rounded-full bg-card shadow transition-transform',
                  dark ? 'translate-x-[1.125rem]' : 'translate-x-0.5',
                )}
              />
            </span>
          </DropdownMenuItem>
          <DropdownMenuItem
            onSelect={(event) => { stayOpen(event); setMode('auto') }}
            aria-current={mode === 'auto' ? 'true' : undefined}
          >
            <Clock aria-hidden="true" />
            <span className="flex-1">Follow time of day</span>
            {mode === 'auto' ? <Check aria-hidden="true" className="text-shift-accent" /> : null}
          </DropdownMenuItem>
        </div>

        <DropdownMenuSeparator className="mx-0 my-0" />
        <div className="space-y-2 p-3">
          {groups.map((group) => (
            <div key={group}>
              <DropdownMenuLabel className="px-0 pt-0 pb-1.5">{group}</DropdownMenuLabel>
              <div className="flex flex-wrap gap-2">
                {palettes
                  .filter((palette) => palette.group === group)
                  .map((palette) => {
                    const shade = palette[shift]
                    const active = palette.id === selected
                    const label = palette.id === DEFAULT_PALETTE ? `${palette.name} (default)` : palette.name
                    return (
                      <DropdownMenuItem
                        key={palette.id}
                        onSelect={(event) => { stayOpen(event); setPalette(palette.id) }}
                        aria-label={`${label} palette`}
                        aria-current={active ? 'true' : undefined}
                        title={label}
                        className={cn(
                          'size-8 justify-center rounded-full p-0 ring-offset-2 ring-offset-popover focus:bg-transparent',
                          active ? 'ring-2 ring-foreground' : 'focus:ring-2 focus:ring-ring',
                        )}
                        style={{ background: `linear-gradient(135deg, ${shade.primary} 50%, ${shade.accent} 50%)` }}
                      >
                        {active ? (
                          <Check aria-hidden="true" className="size-4 text-white drop-shadow-[0_0_2px_rgb(0_0_0/0.9)]" />
                        ) : null}
                      </DropdownMenuItem>
                    )
                  })}
              </div>
            </div>
          ))}
          {selected !== DEFAULT_PALETTE || mode !== 'auto' ? (
            <DropdownMenuItem
              onSelect={(event) => { stayOpen(event); setPalette(DEFAULT_PALETTE); setMode('auto') }}
              className="px-0 text-xs text-muted-foreground"
            >
              <RotateCcw aria-hidden="true" />
              Reset to default theme
            </DropdownMenuItem>
          ) : null}
        </div>

        <DropdownMenuSeparator className="mx-0 my-0" />
        <div className="p-1">
          <DropdownMenuItem asChild>
            <Link to="/services" onFocus={() => preloadScreen('/services')}>
              <Server aria-hidden="true" />
              {screens.services.title}
            </Link>
          </DropdownMenuItem>
          {canApprove(user.role) ? (
            <>
              <DropdownMenuItem asChild>
                <Link to="/users" onFocus={() => preloadScreen('/users')}>
                  <Users aria-hidden="true" />
                  {screens.users.title}
                </Link>
              </DropdownMenuItem>
              <DropdownMenuItem asChild>
                <Link to="/settings" onFocus={() => preloadScreen('/settings')}>
                  <SlidersHorizontal aria-hidden="true" />
                  {screens.settings.title}
                </Link>
              </DropdownMenuItem>
            </>
          ) : null}
          <DropdownMenuItem asChild>
            <Link to="/account/password" onFocus={() => preloadScreen('/account/password')}>
              <KeyRound aria-hidden="true" />
              {screens.password.title}
            </Link>
          </DropdownMenuItem>
          {/* No logout endpoint exists (docs/components/auth.md); signing out drops the token here. */}
          <DropdownMenuItem onSelect={onSignOut} className="text-destructive focus:bg-destructive/10 focus:text-destructive">
            <LogOut aria-hidden="true" />
            Sign out
          </DropdownMenuItem>
        </div>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
