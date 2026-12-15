import { Moon, Sun } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { useTheme } from './theme-context'

/**
 * Light/dark switch: a sun by day, a moon by night. Clicking pins the other shift; the palette
 * menu offers "Follow time of day" to hand control back to the clock.
 */
export default function ShiftToggle() {
  const { shift, setMode } = useTheme()
  const next = shift === 'day' ? 'night' : 'day'
  const Icon = shift === 'day' ? Sun : Moon

  return (
    <Button
      variant="outline"
      size="icon"
      onClick={() => setMode(next)}
      aria-label={next === 'night' ? 'Switch to dark mode' : 'Switch to light mode'}
      title={next === 'night' ? 'Dark mode' : 'Light mode'}
    >
      <Icon aria-hidden="true" className="text-shift-accent" />
    </Button>
  )
}
