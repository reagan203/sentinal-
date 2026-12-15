import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import { shiftAt, type Shift } from '@/lib/precinct'
import { paletteById, paletteVariables, type PaletteId } from './palettes'
import {
  PALETTE_STORAGE_KEY,
  readStoredMode,
  readStoredPalette,
  SHIFT_MODE_STORAGE_KEY,
  store,
  ThemeContext,
  type ShiftMode,
} from './theme-context'

/** How often auto mode re-checks the clock for a shift change. */
const CLOCK_CHECK_MS = 60_000
/** How long colour transitions stay enabled after a theme change (a little over the 200 ms fade). */
const SHIFT_HANDOVER_MS = 300

interface ThemeProviderProps {
  children: ReactNode
  /** Clock source (tests). */
  now?: () => Date
}

export function ThemeProvider({ children, now = () => new Date() }: ThemeProviderProps) {
  const [mode, setModeState] = useState<ShiftMode>(readStoredMode)
  const [palette, setPaletteState] = useState<PaletteId>(readStoredPalette)
  const [clockShift, setClockShift] = useState<Shift>(() => shiftAt(now()))

  useEffect(() => {
    if (mode !== 'auto') return
    const check = () => setClockShift(shiftAt(now()))
    check()
    const timer = window.setInterval(check, CLOCK_CHECK_MS)
    return () => window.clearInterval(timer)
    // `now` is a clock source, not reactive state.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode])

  const shift: Shift = mode === 'auto' ? clockShift : mode

  useEffect(() => {
    const root = document.documentElement
    const theme = `${shift}:${palette}`
    const changing = root.dataset.theme !== undefined && root.dataset.theme !== theme
    root.classList.toggle('dark', shift === 'night')
    root.dataset.shift = shift
    root.dataset.theme = theme
    for (const [name, value] of Object.entries(paletteVariables(paletteById(palette), shift))) {
      root.style.setProperty(name, value)
    }
    if (!changing) return
    // Colour transitions run only during a handover (see .shift-changing in index.css).
    root.classList.add('shift-changing')
    const timer = window.setTimeout(() => root.classList.remove('shift-changing'), SHIFT_HANDOVER_MS)
    return () => {
      window.clearTimeout(timer)
      root.classList.remove('shift-changing')
    }
  }, [shift, palette])

  const setMode = useCallback((next: ShiftMode) => {
    setModeState(next)
    store(SHIFT_MODE_STORAGE_KEY, next === 'auto' ? null : next)
  }, [])

  const setPalette = useCallback((next: PaletteId) => {
    setPaletteState(next)
    store(PALETTE_STORAGE_KEY, next)
  }, [])

  const value = useMemo(
    () => ({ mode, shift, setMode, palette, setPalette }),
    [mode, shift, setMode, palette, setPalette],
  )
  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>
}
