import { Link, useLocation } from 'react-router'
import { isSectionActive, navItems } from '../../app/navigation'
import { Separator } from '@/components/ui/separator'
import { cn } from '@/lib/utils'

export default function Sidebar() {
  const { pathname } = useLocation()

  return (
    <aside
      aria-label="Primary"
      className="shrink-0 border-b border-border bg-card md:w-64 md:border-b-0 md:border-r"
    >
      <div className="flex items-center gap-2 px-5 py-4">
        <span className="size-2.5 rounded-full bg-status-healthy" aria-hidden="true" />
        <span className="text-sm font-semibold tracking-wide text-foreground">Sentinel</span>
      </div>
      <Separator className="hidden md:block" />
      <nav className="px-3 pb-3 md:pt-3">
        <ul className="flex gap-1 overflow-x-auto md:flex-col md:overflow-visible">
          {navItems.map((item) => {
            const active = isSectionActive(pathname, item.section)
            return (
              <li key={item.section}>
                <Link
                  to={item.to}
                  aria-current={active ? 'page' : undefined}
                  className={cn(
                    'flex items-center gap-2.5 whitespace-nowrap rounded-md px-3 py-2 text-sm transition-colors',
                    active
                      ? 'bg-accent font-medium text-foreground'
                      : 'text-muted-foreground hover:bg-accent/60 hover:text-foreground',
                  )}
                >
                  <item.icon className="size-4 shrink-0" aria-hidden="true" />
                  {item.label}
                </Link>
              </li>
            )
          })}
        </ul>
      </nav>
    </aside>
  )
}
