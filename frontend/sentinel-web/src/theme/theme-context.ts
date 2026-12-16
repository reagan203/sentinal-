import { createContext, useContext } from 'react'
import type { Shift } from '@/lib/precinct'
import { DEFAULT_PALETTE, palettes, type PaletteId } from './palettes'

/** 'auto' follows the local clock (day shift 07:00 to 19:00); 'day' and 'night' pin a shift. */
export type ShiftMode = 'auto' | Shift

export interface ThemeContextValue {
  mode: ShiftMode
  /** The shift currently on screen. */
  shift: Shift
  setMode: (mode: ShiftMode) => void
  palette: PaletteId
  setPalette: (palette: PaletteId) => void
}

export const ThemeContext = createContext<ThemeContextValue | null>(null)

export function useTheme(): ThemeContextValue {
  const value = useContext(ThemeContext)
  if (!value) throw new Error('useTheme must be used inside ThemeProvider')
  return value
}

export const SHIFT_MODE_STORAGE_KEY = 'sentinel.shiftMode'
export const PALETTE_STORAGE_KEY = 'sentinel.palette'

function read(key: string): string | null {
  try {
    return window.localStorage.getItem(key)
  } catch {
    return null
  }
}

export function readStoredMode(): ShiftMode {
  const stored = read(SHIFT_MODE_STORAGE_KEY)
  return stored === 'day' || stored === 'night' ? stored : 'auto'
}

export function readStoredPalette(): PaletteId {
  const stored = read(PALETTE_STORAGE_KEY)
  return palettes.find((palette) => palette.id === stored)?.id ?? DEFAULT_PALETTE
}

export function store(key: string, value: string | null): void {
  try {
    if (value === null) window.localStorage.removeItem(key)
    else window.localStorage.setItem(key, value)
  } catch {
    // Storage can be unavailable (private mode); the choice then lasts for this session only.
  }
}
