import { act, fireEvent, render, screen } from '@testing-library/react'
import ShiftToggle from './ShiftToggle'
import { PALETTE_STORAGE_KEY, SHIFT_MODE_STORAGE_KEY, useTheme } from './theme-context'
import { ThemeProvider } from './ThemeProvider'

const at = (hour: number) => () => new Date(2026, 11, 15, hour, 0)

function PaletteProbe() {
  const { palette, setPalette, setMode } = useTheme()
  return (
    <>
      <span data-testid="palette">{palette}</span>
      <button type="button" onClick={() => setPalette('neon')}>
        Neon
      </button>
      <button type="button" onClick={() => setMode('auto')}>
        Follow clock
      </button>
    </>
  )
}

function renderTheme(now: () => Date) {
  return render(
    <ThemeProvider now={now}>
      <ShiftToggle />
      <PaletteProbe />
    </ThemeProvider>,
  )
}

const root = document.documentElement
const isDark = () => root.classList.contains('dark')

describe('ThemeProvider', () => {
  beforeEach(() => {
    window.localStorage.clear()
    root.classList.remove('dark', 'shift-changing')
    delete root.dataset.shift
    delete root.dataset.theme
    root.removeAttribute('style')
  })

  it('follows the clock until the user picks a mode', () => {
    renderTheme(at(22))
    expect(isDark()).toBe(true)
    expect(screen.getByRole('button', { name: 'Switch to light mode' })).toBeInTheDocument()
  })

  it('uses light mode during the day', () => {
    renderTheme(at(10))
    expect(isDark()).toBe(false)
    expect(screen.getByRole('button', { name: 'Switch to dark mode' })).toBeInTheDocument()
  })

  it('toggles between light and dark and remembers the choice', () => {
    renderTheme(at(10))
    fireEvent.click(screen.getByRole('button', { name: 'Switch to dark mode' }))
    expect(isDark()).toBe(true)
    expect(window.localStorage.getItem(SHIFT_MODE_STORAGE_KEY)).toBe('night')

    fireEvent.click(screen.getByRole('button', { name: 'Switch to light mode' }))
    expect(isDark()).toBe(false)
    expect(window.localStorage.getItem(SHIFT_MODE_STORAGE_KEY)).toBe('day')

    fireEvent.click(screen.getByRole('button', { name: 'Follow clock' }))
    expect(window.localStorage.getItem(SHIFT_MODE_STORAGE_KEY)).toBeNull()
  })

  it('restores a pinned mode from storage', () => {
    window.localStorage.setItem(SHIFT_MODE_STORAGE_KEY, 'night')
    renderTheme(at(10))
    expect(isDark()).toBe(true)
  })

  it('applies the chosen palette with readable text on its colours', () => {
    renderTheme(at(22))
    expect(root.style.getPropertyValue('--primary')).toBe('#3b6fe0')

    fireEvent.click(screen.getByRole('button', { name: 'Neon' }))
    expect(screen.getByTestId('palette')).toHaveTextContent('neon')
    expect(window.localStorage.getItem(PALETTE_STORAGE_KEY)).toBe('neon')
    expect(root.style.getPropertyValue('--primary')).toBe('#ff2a6d')
    // Hot pink is light enough that dark ink reads better than white.
    expect(root.style.getPropertyValue('--primary-foreground')).toBe('#0b0e14')
  })

  it('enables colour transitions only briefly around a change', () => {
    vi.useFakeTimers()
    try {
      renderTheme(at(10))
      expect(root.classList.contains('shift-changing')).toBe(false)

      fireEvent.click(screen.getByRole('button', { name: 'Switch to dark mode' }))
      expect(root.classList.contains('shift-changing')).toBe(true)

      act(() => vi.advanceTimersByTime(300))
      expect(root.classList.contains('shift-changing')).toBe(false)
    } finally {
      vi.useRealTimers()
    }
  })
})
