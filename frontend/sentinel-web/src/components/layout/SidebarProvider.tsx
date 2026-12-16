import { useEffect, useMemo, useState, type ReactNode } from 'react'
import { useLocation } from 'react-router'
import { SidebarContext, SIDEBAR_ID, isToggleShortcut, type SidebarContextValue } from './sidebar-context'

export function SidebarProvider({ children }: { children: ReactNode }) {
  const [expanded, setExpanded] = useState(false)
  const [mobileOpen, setMobileOpen] = useState(false)
  const { pathname } = useLocation()

  // Following a link closes the mobile drawer and the expanded rail.
  const [lastPath, setLastPath] = useState(pathname)
  if (lastPath !== pathname) {
    setLastPath(pathname)
    setMobileOpen(false)
    setExpanded(false)
  }

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (isToggleShortcut(event)) {
        event.preventDefault()
        setExpanded((current) => !current)
      } else if (event.key === 'Escape') {
        setMobileOpen(false)
        setExpanded(false)
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [])

  // A click anywhere outside the sidebar closes the expanded rail.
  useEffect(() => {
    if (!expanded) return
    const onPointerDown = (event: PointerEvent) => {
      const sidebar = document.getElementById(SIDEBAR_ID)
      const target = event.target
      if (!(target instanceof Element) || !sidebar) return
      // Menus opened from the sidebar (the account menu) render in a portal; using them is not "elsewhere".
      if (sidebar.contains(target) || target.closest('[data-radix-popper-content-wrapper]')) return
      setExpanded(false)
    }
    document.addEventListener('pointerdown', onPointerDown)
    return () => document.removeEventListener('pointerdown', onPointerDown)
  }, [expanded])

  const value = useMemo<SidebarContextValue>(
    () => ({ expanded, setExpanded, mobileOpen, setMobileOpen }),
    [expanded, mobileOpen],
  )
  return <SidebarContext.Provider value={value}>{children}</SidebarContext.Provider>
}
