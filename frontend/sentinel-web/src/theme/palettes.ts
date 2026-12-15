import type { Shift } from '@/lib/precinct'

/**
 * User-selectable accent palettes (UI-07). Surfaces and status colours stay fixed so health always
 * reads the same; a palette recolours the brand accents. Text placed on a palette colour is not
 * hand-picked: readableOn() chooses whichever ink has the higher WCAG contrast, and palettes.test.ts
 * checks every palette against AA in both shifts.
 */
export interface PaletteShade {
  /** Buttons, selected states, focus rings. */
  primary: string
  /** Icons, rules and highlights drawn on the page background. */
  accent: string
  /** The chart line and fill. */
  chart: string
  /** Trim drawn on the navy-black badge (role badge, logo edge). */
  trim: string
}

export interface Palette {
  id: string
  name: string
  group: 'Classic' | 'Cyberpunk'
  day: PaletteShade
  night: PaletteShade
}

export const palettes = [
  {
    id: 'precinct',
    group: 'Classic',
    name: 'Precinct',
    day: { primary: '#1e3a8a', accent: '#8a5304', chart: '#1e3a8a', trim: '#c9a227' },
    night: { primary: '#3b6fe0', accent: '#f5b544', chart: '#f5b544', trim: '#f5b544' },
  },
  {
    id: 'emerald',
    group: 'Classic',
    name: 'Emerald',
    day: { primary: '#065f46', accent: '#047857', chart: '#047857', trim: '#34d399' },
    night: { primary: '#10b981', accent: '#34d399', chart: '#34d399', trim: '#34d399' },
  },
  {
    id: 'ocean',
    group: 'Classic',
    name: 'Ocean',
    day: { primary: '#0e7490', accent: '#0e7490', chart: '#0891b2', trim: '#67e8f9' },
    night: { primary: '#0891b2', accent: '#22d3ee', chart: '#22d3ee', trim: '#67e8f9' },
  },
  {
    id: 'violet',
    group: 'Classic',
    name: 'Violet',
    day: { primary: '#5b21b6', accent: '#6d28d9', chart: '#6d28d9', trim: '#c4b5fd' },
    night: { primary: '#7c3aed', accent: '#a78bfa', chart: '#a78bfa', trim: '#c4b5fd' },
  },
  {
    id: 'crimson',
    group: 'Classic',
    name: 'Crimson',
    day: { primary: '#9f1239', accent: '#be123c', chart: '#be123c', trim: '#fda4af' },
    night: { primary: '#e11d48', accent: '#fb7185', chart: '#fb7185', trim: '#fda4af' },
  },
  {
    id: 'sunset',
    group: 'Classic',
    name: 'Sunset',
    day: { primary: '#c2410c', accent: '#c2410c', chart: '#ea580c', trim: '#fdba74' },
    night: { primary: '#ea580c', accent: '#fb923c', chart: '#fb923c', trim: '#fdba74' },
  },
  {
    id: 'graphite',
    group: 'Classic',
    name: 'Graphite',
    day: { primary: '#27272a', accent: '#3f3f46', chart: '#27272a', trim: '#e4e4e7' },
    night: { primary: '#e4e4e7', accent: '#d4d4d8', chart: '#e4e4e7', trim: '#e4e4e7' },
  },
  // Cyberpunk: neon accents that glow on the night watch, deepened by day so text stays readable.
  {
    id: 'neon',
    group: 'Cyberpunk',
    name: 'Neon',
    day: { primary: '#be185d', accent: '#0e7490', chart: '#be185d', trim: '#f472b6' },
    night: { primary: '#ff2a6d', accent: '#05d9e8', chart: '#05d9e8', trim: '#ff79c6' },
  },
  {
    id: 'synthwave',
    group: 'Cyberpunk',
    name: 'Synthwave',
    day: { primary: '#7e22ce', accent: '#a21caf', chart: '#a21caf', trim: '#f0abfc' },
    night: { primary: '#b026ff', accent: '#ff4fd8', chart: '#ff4fd8', trim: '#f0abfc' },
  },
  {
    id: 'night-city',
    group: 'Cyberpunk',
    name: 'Night City',
    day: { primary: '#854d0e', accent: '#854d0e', chart: '#0e7490', trim: '#fde047' },
    night: { primary: '#fcee0a', accent: '#fcee0a', chart: '#00f0ff', trim: '#fcee0a' },
  },
  {
    id: 'matrix',
    group: 'Cyberpunk',
    name: 'Matrix',
    day: { primary: '#166534', accent: '#15803d', chart: '#15803d', trim: '#4ade80' },
    night: { primary: '#00ff41', accent: '#00ff41', chart: '#00ff41', trim: '#00ff41' },
  },
] as const satisfies readonly Palette[]

export type PaletteId = (typeof palettes)[number]['id']
export const DEFAULT_PALETTE: PaletteId = 'precinct'

export function paletteById(id: string): Palette {
  return palettes.find((palette) => palette.id === id) ?? palettes[0]
}

/** Page surfaces the palette colours are drawn on (must match index.css). */
export const surfaces: Record<Shift, { background: string; card: string; badgeInk: string }> = {
  day: { background: '#f7f5f0', card: '#ffffff', badgeInk: '#0f1a2e' },
  night: { background: '#0b0e14', card: '#121722', badgeInk: '#0f1a2e' },
}

export const LIGHT_INK = '#ffffff'
export const DARK_INK = '#0b0e14'

function channel(value: number): number {
  const c = value / 255
  return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
}

/** WCAG relative luminance of a #rrggbb colour. */
export function luminance(hex: string): number {
  const n = Number.parseInt(hex.slice(1), 16)
  return 0.2126 * channel((n >> 16) & 255) + 0.7152 * channel((n >> 8) & 255) + 0.0722 * channel(n & 255)
}

/** WCAG contrast ratio between two #rrggbb colours (1 to 21). */
export function contrast(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi + 0.05) / (lo + 0.05)
}

/** The ink (white or near-black) that reads best on a colour. */
export function readableOn(background: string): string {
  return contrast(LIGHT_INK, background) >= contrast(DARK_INK, background) ? LIGHT_INK : DARK_INK
}

/** CSS custom properties a palette sets for a shift. */
export function paletteVariables(palette: Palette, shift: Shift): Record<string, string> {
  const shade = palette[shift]
  const surface = surfaces[shift]
  return {
    '--primary': shade.primary,
    '--primary-foreground': readableOn(shade.primary),
    '--ring': shift === 'day' ? shade.primary : shade.accent,
    '--shift-accent': shade.accent,
    '--chart': shade.chart,
    '--badge-gold': shade.trim,
    // Selected and hover surfaces pick up a tint of the palette; text on them stays the page ink.
    '--accent': `color-mix(in srgb, ${shade.accent} ${shift === 'day' ? 12 : 16}%, ${surface.card})`,
  }
}
