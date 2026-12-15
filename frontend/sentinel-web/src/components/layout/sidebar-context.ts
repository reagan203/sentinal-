import { createContext, useContext } from 'react'

export interface SidebarContextValue {
  /**
   * Desktop rail expanded over the page. Hovering (or focusing) the rail expands it; a click
   * elsewhere, Esc or Ctrl+B closes it.
   */
  expanded: boolean
  setExpanded: (expanded: boolean) => void
  /** Mobile drawer open. */
  mobileOpen: boolean
  setMobileOpen: (open: boolean) => void
}

export const SidebarContext = createContext<SidebarContextValue | null>(null)

export function useSidebar(): SidebarContextValue {
  const value = useContext(SidebarContext)
  if (!value) throw new Error('useSidebar must be used inside SidebarProvider')
  return value
}

export const SIDEBAR_ID = 'primary-sidebar'

/** Ctrl+B (Cmd+B on macOS), except while typing, where it means bold. */
export function isToggleShortcut(event: KeyboardEvent): boolean {
  if (event.key.toLowerCase() !== 'b' || !(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) {
    return false
  }
  const target = event.target
  if (target instanceof HTMLElement) {
    if (target.isContentEditable) return false
    if (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement || target instanceof HTMLSelectElement) {
      return false
    }
  }
  return true
}
