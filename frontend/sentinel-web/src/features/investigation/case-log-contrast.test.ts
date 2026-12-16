import { readFileSync } from 'node:fs'
import path from 'node:path'
import { contrast } from '@/theme/palettes'

// UI-T35 regression: the Case log's tag colours must stay readable (4.5:1) on the console, on a
// hovered row (hover:bg-term-fg/5), and, for what an alert row holds (its tag, time and text), on
// an alert row (bg-status-critical/10) hovered or not, in both shifts.
// Playwright's axe scan caught SHIP (4.39:1) and HUMAN (4.31:1) on a hovered row in the day shift.
const css = readFileSync(path.resolve(__dirname, '../../index.css'), 'utf8')

function block(selector: string): Record<string, string> {
  const start = css.indexOf(`${selector} {`)
  const body = css.slice(start, css.indexOf('\n}', start))
  return Object.fromEntries([...body.matchAll(/(--[\w-]+):\s*(#[0-9a-f]{6})/gi)].map((m) => [m[1], m[2]]))
}

/** `fg` at `alpha` over `bg`, as Tailwind's /5 and /10 opacity modifiers paint it. */
function over(fg: string, bg: string, alpha: number): string {
  const channel = (hex: string, i: number) => parseInt(hex.slice(1 + i * 2, 3 + i * 2), 16)
  return `#${[0, 1, 2]
    .map((i) => Math.round(channel(fg, i) * alpha + channel(bg, i) * (1 - alpha)).toString(16).padStart(2, '0'))
    .join('')}`
}

const TAGS = ['detect', 'state', 'agent', 'evidence', 'sandbox', 'human', 'ship', 'alert', 'closed', 'dim']

describe.each([
  ['day shift', ':root'],
  ['night watch', '.dark'],
])('Case log colours in the %s', (_name, selector) => {
  const vars = { ...block(':root'), ...block(selector) }
  const console = vars['--term-bg']
  const hovered = over(vars['--term-fg'], console, 0.05)
  const alertRow = over(vars['--status-critical'], console, 0.1)
  const hoveredAlertRow = over(vars['--term-fg'], alertRow, 0.05)
  const ratio = (fg: string, bg: string) => Math.round(contrast(fg, bg) * 100) / 100

  it.each(TAGS)('%s reaches 4.5:1 on the console and on a hovered row', (tag) => {
    const colour = vars[`--term-${tag}`]
    expect(ratio(colour, console)).toBeGreaterThanOrEqual(4.5)
    expect(ratio(colour, hovered)).toBeGreaterThanOrEqual(4.5)
  })

  it.each(['alert', 'dim', 'fg'])('%s reaches 4.5:1 on an alert row, hovered or not', (tag) => {
    const colour = vars[`--term-${tag}`]
    expect(ratio(colour, alertRow)).toBeGreaterThanOrEqual(4.5)
    expect(ratio(colour, hoveredAlertRow)).toBeGreaterThanOrEqual(4.5)
  })
})
