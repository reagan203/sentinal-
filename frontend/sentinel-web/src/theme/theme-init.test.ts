import script from '../../public/theme-init.js?raw'
import { shiftAt } from '@/lib/precinct'
import { SHIFT_MODE_STORAGE_KEY } from './theme-context'

/** Runs the pre-paint bootstrap exactly as the browser would, then reports the theme it picked. */
function bootAt(hour: number): 'day' | 'night' {
  vi.setSystemTime(new Date(2026, 11, 15, hour, 30))
  document.documentElement.className = ''
  new Function(script)()
  return document.documentElement.classList.contains('dark') ? 'night' : 'day'
}

describe('theme-init.js', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => {
    vi.useRealTimers()
    localStorage.clear()
    document.documentElement.className = ''
  })

  it('follows the same day and night hours as the app when nothing is saved', () => {
    for (let hour = 0; hour < 24; hour++) {
      expect(bootAt(hour)).toBe(shiftAt(new Date(2026, 11, 15, hour, 30)))
    }
  })

  it('honours a saved day or night choice whatever the time', () => {
    localStorage.setItem(SHIFT_MODE_STORAGE_KEY, 'night')
    expect(bootAt(12)).toBe('night')
    localStorage.setItem(SHIFT_MODE_STORAGE_KEY, 'day')
    expect(bootAt(23)).toBe('day')
  })

  it('treats a saved auto mode as the clock', () => {
    localStorage.setItem(SHIFT_MODE_STORAGE_KEY, 'auto')
    expect(bootAt(3)).toBe('night')
    expect(bootAt(10)).toBe('day')
  })
})
