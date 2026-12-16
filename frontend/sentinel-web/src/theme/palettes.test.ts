import { contrast, DARK_INK, LIGHT_INK, paletteById, palettes, paletteVariables, readableOn, surfaces } from './palettes'

const AA_TEXT = 4.5
const AA_GRAPHICS = 3

describe('readableOn', () => {
  it('puts white ink on dark colours and dark ink on light ones', () => {
    expect(readableOn('#1e3a8a')).toBe(LIGHT_INK)
    expect(readableOn('#f5b544')).toBe(DARK_INK)
  })
})

describe.each(palettes.map((palette) => [palette.name, palette] as const))('%s palette', (_name, palette) => {
  it.each(['day', 'night'] as const)('meets WCAG AA in the %s shift', (shift) => {
    const shade = palette[shift]
    const surface = surfaces[shift]
    const vars = paletteVariables(palette, shift)

    // Button text on the primary colour.
    expect(contrast(vars['--primary-foreground'], shade.primary)).toBeGreaterThanOrEqual(AA_TEXT)
    // Accent used as text and icons on the page and on cards.
    expect(contrast(shade.accent, surface.background)).toBeGreaterThanOrEqual(AA_TEXT)
    expect(contrast(shade.accent, surface.card)).toBeGreaterThanOrEqual(AA_TEXT)
    // Chart line against the card it is drawn on.
    expect(contrast(shade.chart, surface.card)).toBeGreaterThanOrEqual(AA_GRAPHICS)
    // Trim text on the navy-black badge.
    expect(contrast(shade.trim, surface.badgeInk)).toBeGreaterThanOrEqual(AA_TEXT)
  })
})

describe('paletteById', () => {
  it('falls back to the default palette for an unknown id', () => {
    expect(paletteById('nope').id).toBe('precinct')
  })
})
