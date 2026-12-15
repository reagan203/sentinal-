import { useState, type PointerEvent } from 'react'
import type { MetricPoint } from '@/api/generated/model'
import { chartGeometry } from './error-rate-chart-data'
import { formatPercent, formatTime } from '@/lib/format'

interface ErrorRateChartProps {
  /** At least one point, oldest first. */
  points: readonly MetricPoint[]
  threshold: number | null
}

export default function ErrorRateChart({ points, threshold }: ErrorRateChartProps) {
  const [selected, setSelected] = useState<number | null>(null)
  const { yMax, positions, thresholdY } = chartGeometry(points, threshold)
  const first = points[0]
  const last = points[points.length - 1]
  const index = selected === null ? null : Math.min(selected, points.length - 1)
  const active = index === null ? null : { point: points[index], position: positions[index] }
  const inspected = active?.point ?? last

  function selectNearest(event: PointerEvent<HTMLDivElement>) {
    const { left, width } = event.currentTarget.getBoundingClientRect()
    if (width === 0) return
    const x = ((event.clientX - left) / width) * 100
    let nearest = 0
    positions.forEach((position, i) => {
      if (Math.abs(position.x - x) < Math.abs(positions[nearest].x - x)) nearest = i
    })
    setSelected(nearest)
  }

  const label =
    `Error rate, ${points.length} points from ${formatTime(first.timestamp)} to ${formatTime(last.timestamp)} UTC` +
    (threshold === null ? '' : `, alert threshold ${formatPercent(threshold)}`)

  return (
    <div>
      <div className="flex gap-2">
        <div
          className="relative h-56 w-10 shrink-0 text-right text-xs tabular-nums text-muted-foreground"
          aria-hidden="true"
        >
          {[yMax, yMax / 2, 0].map((tick, i) => (
            <span key={tick} className="absolute right-0 -translate-y-1/2" style={{ top: `${i * 50}%` }}>
              {formatPercent(tick, 0)}
            </span>
          ))}
        </div>
        <div
          className="relative h-56 min-w-0 flex-1 rounded-sm focus-within:ring-2 focus-within:ring-ring"
          onPointerMove={selectNearest}
          onPointerLeave={() => setSelected(null)}
        >
          {/* The SVG stretches to the container; strokes keep their width and all text is HTML. */}
          <svg
            role="img"
            aria-label={label}
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            className="absolute inset-0 size-full overflow-visible"
          >
            {[0, 50, 100].map((y) => (
              <line key={y} x1="0" x2="100" y1={y} y2={y} className="stroke-border" vectorEffect="non-scaling-stroke" />
            ))}
            <polyline
              data-testid="error-rate-line"
              points={positions.map(({ x, y }) => `${x},${y}`).join(' ')}
              fill="none"
              strokeWidth="2"
              strokeLinejoin="round"
              strokeLinecap="round"
              className="stroke-ring"
              vectorEffect="non-scaling-stroke"
            />
            {thresholdY === null ? null : (
              <line
                data-testid="threshold-line"
                x1="0"
                x2="100"
                y1={thresholdY}
                y2={thresholdY}
                strokeWidth="2"
                strokeDasharray="6 4"
                className="stroke-status-critical"
                vectorEffect="non-scaling-stroke"
              />
            )}
            {active ? (
              <line
                x1={active.position.x}
                x2={active.position.x}
                y1="0"
                y2="100"
                className="stroke-muted-foreground"
                vectorEffect="non-scaling-stroke"
              />
            ) : null}
          </svg>
          {thresholdY === null || threshold === null ? null : (
            <span
              className="pointer-events-none absolute left-1 -translate-y-full px-1 pb-0.5 text-xs font-medium text-foreground"
              style={{ top: `${thresholdY}%` }}
            >
              Alert threshold {formatPercent(threshold)}
            </span>
          )}
          {active ? (
            <>
              <span
                aria-hidden="true"
                className="pointer-events-none absolute size-2.5 -translate-x-1/2 -translate-y-1/2 rounded-full bg-ring ring-2 ring-card"
                style={{ left: `${active.position.x}%`, top: `${active.position.y}%` }}
              />
              <div
                aria-hidden="true"
                className="pointer-events-none absolute top-0 z-10 whitespace-nowrap rounded-md border bg-popover px-2 py-1 text-xs text-popover-foreground"
                style={
                  active.position.x > 50
                    ? { right: `calc(${100 - active.position.x}% + 0.5rem)` }
                    : { left: `calc(${active.position.x}% + 0.5rem)` }
                }
              >
                <strong className="text-sm">{formatPercent(active.point.value)}</strong>
                <span className="ml-2 text-muted-foreground">{formatTime(active.point.timestamp)} UTC</span>
              </div>
            </>
          ) : null}
          {/* Keyboard equivalent of hovering: the arrow keys move along the points. */}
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
