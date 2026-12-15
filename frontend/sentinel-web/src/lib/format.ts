/** 0.428 -> '42.8%' */
export function formatPercent(fraction: number, digits = 1): string {
  return `${(fraction * 100).toFixed(digits)}%`
}

/** '14:35:00'; always UTC, like the incident timestamps. */
export function formatTime(iso: string): string {
  return new Date(iso).toISOString().slice(11, 19)
}

/** '2026-11-28 14:35:00 UTC' */
export function formatDateTime(iso: string): string {
  return `${new Date(iso).toISOString().slice(0, 19).replace('T', ' ')} UTC`
}
