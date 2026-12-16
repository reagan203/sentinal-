import { useState, type ReactNode } from 'react'
import type { MetricPoint } from '@/api/generated/model'
import { chartGeometry } from './error-rate-chart-data'
import { formatPercent, formatTime } from '@/lib/format'
import { cn } from '@/lib/utils'

interface ErrorRateChartProps {
  /** At least one point, oldest first. */
  points: readonly MetricPoint[]
  threshold: number | null
  /** Small labels shown beside the headline figures (e.g. simulated data, point count). */
  meta?: ReactNode
}

/**
 * Error rate as a column chart (UI-07). Spiky error data reads better as one bar per sample than as
 * a line: bars over the alert threshold turn red, the newest bar is solid, and hovering (or the
 * arrow keys) inspects a sample.
 */
export default function ErrorRateChart({ points, threshold, meta }: ErrorRateChartProps) {
  const [selected, setSelected] = useState<number | null>(null)
  const { yMax, thresholdY } = chartGeometry(points, threshold)
  const first = points[0]
  const last = points[points.length - 1]
  const index = selected === null ? null : Math.min(selected, points.length - 1)
  const inspected = index === null ? last : points[index]

  const over = (point: MetricPoint) => threshold !== null && point.value > threshold
  const peak = points.reduce((max, point) => (point.value > max.value ? point : max), first)
  const breaches = points.filter(over).length

  const label =
    `Error rate, ${points.length} points from ${formatTime(first.timestamp)} to ${formatTime(last.timestamp)} UTC` +
    (threshold === null ? '' : `, alert threshold ${formatPercent(threshold)}`)

  const figures = [
    {
      label: index === null ? 'Now' : `${formatTime(inspected.timestamp)} UTC`,
      value: formatPercent(inspected.value),
      alert: over(inspected),
    },
    { label: 'Peak', value: formatPercent(peak.value), alert: over(peak) },
    ...(threshold === null
      ? []
      : [{ label: 'Over threshold', value: `${breaches}/${points.length}`, alert: breaches > 0 }]),
  ]

  return (
    <div>
      <div className="mb-4 flex flex-wrap items-end justify-between gap-4">
        <dl className="flex gap-6">
          {figures.map((figure, i) => (
            <div key={i}>
              <dt className="text-xs tabular-nums text-muted-foreground">{figure.label}</dt>
              <dd
                className={cn(
                  'text-2xl font-semibold tabular-nums',
                  figure.alert ? 'text-status-critical' : 'text-shift-accent',
                )}
              >
                {figure.value}
              </dd>
            </div>
          ))}
        </dl>
        {meta ? <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">{meta}</div> : null}
      </div>

      <div className="flex gap-2">
        <div
          className="relative h-48 w-10 shrink-0 text-right text-xs tabular-nums text-muted-foreground"
          aria-hidden="true"
        >
          {[yMax, yMax / 2, 0].map((tick, i) => (
            <span key={tick} className="absolute right-0 -translate-y-1/2" style={{ top: `${i * 50}%` }}>
              {formatPercent(tick, 0)}
            </span>
          ))}
        </div>
        <div className="relative h-48 min-w-0 flex-1 rounded-sm focus-within:ring-2 focus-within:ring-ring">
          {[0, 50].map((top) => (
            <div
              key={top}
              aria-hidden="true"
              className="absolute inset-x-0 border-t border-dashed border-border"
              style={{ top: `${top}%` }}
            />
          ))}
          <div aria-hidden="true" className="absolute inset-x-0 bottom-0 border-t border-border" />

          <div
            role="img"
            aria-label={label}
            data-testid="error-rate-series"
            className="absolute inset-0 flex items-end gap-px"
            onPointerLeave={() => setSelected(null)}
          >
            {points.map((point, i) => {
              // Quiet samples keep a visible stub so the palette colour reads across the whole chart.
              const height = Math.max(4, (point.value / yMax) * 100)
              const breach = over(point)
              // Over the threshold, only the excess is red: the part up to the threshold keeps the
              // palette colour, so the bar shows both the normal level and how far it overshoots.
              const safeShare = breach && threshold !== null ? (threshold / point.value) * 100 : 100
              const isLast = i === points.length - 1
              const isSelected = i === index
              const dimmed = index !== null && !isSelected
              return (
                <div
                  key={point.timestamp}
                  data-testid="error-rate-bar"
                  className="flex h-full min-w-0 flex-1 items-end"
                  onPointerEnter={() => setSelected(i)}
                >
                  <div
                    className={cn(
                      'w-full rounded-t-[3px] transition-opacity duration-150',
                      dimmed ? 'opacity-30' : isSelected || isLast || breach ? 'opacity-100' : 'opacity-70',
                    )}
                    style={{
                      height: `${height}%`,
                      background: breach
                        ? `linear-gradient(to top, var(--chart) ${safeShare}%, var(--status-critical) ${safeShare}%)`
                        : 'var(--chart)',
                    }}
                  />
                </div>
              )
            })}
          </div>

          {thresholdY === null || threshold === null ? null : (
            <div
              data-testid="threshold-line"
              data-y={thresholdY}
              aria-hidden="true"
              className="pointer-events-none absolute inset-x-0 border-t-2 border-dashed border-status-critical"
              style={{ top: `${thresholdY}%` }}
            >
              <span className="absolute left-1 -translate-y-full rounded-sm bg-card/80 px-1 pb-0.5 text-xs font-medium text-status-critical">
                Alert threshold {formatPercent(threshold)}
              </span>
            </div>
          )}

          {/* Keyboard equivalent of hovering: the arrow keys move along the samples. */}
          <input
            type="range"
            className="sr-only"
            aria-label="Inspect error rate point"
            min={0}
            max={points.length - 1}
            value={index ?? points.length - 1}
            aria-valuetext={`${formatTime(inspected.timestamp)} UTC, ${formatPercent(inspected.value)}`}
            onFocus={() => setSelected(points.length - 1)}
            onBlur={() => setSelected(null)}
            onChange={(event) => setSelected(Number(event.target.value))}
          />
        </div>
      </div>
      <div className="mt-2 flex justify-between pl-12 text-xs tabular-nums text-muted-foreground" aria-hidden="true">
        <span>{formatTime(first.timestamp)}</span>
        <span>{formatTime(last.timestamp)} UTC</span>
      </div>
      <details className="mt-4 text-sm">
        <summary className="cursor-pointer text-muted-foreground hover:text-foreground">View data as a table</summary>
        <div className="mt-2 max-h-56 overflow-y-auto">
          <table className="w-full text-left tabular-nums">
            <thead>
              <tr>
                <th className="py-1 font-medium">Time (UTC)</th>
                <th className="py-1 font-medium">Error rate</th>
              </tr>
            </thead>
            <tbody>
              {points.map((point) => (
                <tr key={point.timestamp} className="border-t">
                  <td className="py-1">{formatTime(point.timestamp)}</td>
                  <td className="py-1">{formatPercent(point.value)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </div>
  )
}
