import type { DetectionRule, MetricPoint } from '@/api/generated/model'

export const CHART_POINTS = 60

/** The newest 60 samples as returned by the API: no averaging, resampling or padding. */
export function latestPoints(points: readonly MetricPoint[]): MetricPoint[] {
  return [...points].sort((a, b) => Date.parse(a.timestamp) - Date.parse(b.timestamp)).slice(-CHART_POINTS)
}

/** The enabled rule's threshold: a 0..1 ratio for ErrorRate and PoolUsage, milliseconds for LatencyP95. */
export function ruleThreshold(rules: readonly DetectionRule[], kind: DetectionRule['kind']): number | null {
  return rules.find((rule) => rule.kind === kind && rule.enabled)?.threshold ?? null
}

export interface ChartGeometry {
  yMax: number
  /** Position of each point as a percentage of the plot, from the top left. */
  positions: { x: number; y: number }[]
  thresholdY: number | null
}

export function chartGeometry(points: readonly MetricPoint[], threshold: number | null): ChartGeometry {
  const highest = Math.max(threshold ?? 0, ...points.map((point) => point.value))
  // 10% headroom, rounded up to the next 10%, so the highest value is not drawn on the edge.
  const yMax = Math.min(1, Math.max(0.1, Math.ceil(highest * 11) / 10))
  const y = (value: number) => (1 - value / yMax) * 100
  const times = points.map((point) => Date.parse(point.timestamp))
  const start = times[0] ?? 0
  const span = (times.at(-1) ?? 0) - start
  return {
    yMax,
    positions: points.map((point, i) => ({
      x: span > 0 ? ((times[i] - start) / span) * 100 : 50,
      y: y(point.value),
    })),
    thresholdY: threshold === null ? null : y(threshold),
  }
}
