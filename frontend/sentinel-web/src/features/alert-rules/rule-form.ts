import {
  updateDetectionRuleRequestWindowsMax as WINDOWS_MAX,
  updateDetectionRuleRequestWindowsMin as WINDOWS_MIN,
  type DetectionRule,
  type UpdateDetectionRuleRequest,
} from '@/api/generated/model'

type Kind = DetectionRule['kind']

export const ruleText: Record<Kind, { title: string; description: string; unit: '%' | 'ms' }> = {
  ErrorRate: { title: 'Error rate', description: 'Share of requests that end in a server error (5xx).', unit: '%' },
  LatencyP95: { title: 'Response time (p95)', description: '95% of requests are faster than this.', unit: 'ms' },
  PoolUsage: { title: 'Connection pool', description: 'Share of the database connections in use.', unit: '%' },
}

/** The form's text, so a half-typed number is not changed under the user. */
export interface RuleForm {
  threshold: string
  minRequests: string
  windows: string
  enabled: boolean
}

export type RuleErrors = Partial<Record<'threshold' | 'minRequests' | 'windows', string>>

/** Drops binary rounding noise: 0.07 * 100 is 7.000000000000001. */
const tidy = (value: number) => Number(value.toFixed(6))

/**
 * The API stores shares as a 0..1 ratio and shows them here as percentages. A pool threshold above 1
 * is already a percentage (DetectionEvaluator.Normalize).
 */
export function toForm(rule: DetectionRule): RuleForm {
  const percent = ruleText[rule.kind].unit === '%' && !(rule.kind === 'PoolUsage' && rule.threshold > 1)
  return {
    threshold: String(percent ? tidy(rule.threshold * 100) : rule.threshold),
    minRequests: String(rule.minRequests),
    windows: String(rule.windows),
    enabled: rule.enabled,
  }
}

/** Number('') is 0, so an empty field needs its own check. */
const parse = (text: string) => (text.trim() === '' ? Number.NaN : Number(text))
const isWhole = (value: number, min: number, max: number) => Number.isInteger(value) && value >= min && value <= max
/** The API reads minRequests as a 32-bit integer. */
const INT32_MAX = 2_147_483_647

export function readForm(
  kind: Kind,
  form: RuleForm,
): { request: UpdateDetectionRuleRequest; errors?: never } | { request?: never; errors: RuleErrors } {
  const isShare = ruleText[kind].unit === '%'
  const threshold = parse(form.threshold)
  const minRequests = parse(form.minRequests)
  const windows = parse(form.windows)
  const errors: RuleErrors = {}
  if (isShare ? !(threshold > 0 && threshold < 100) : !(threshold > 0 && Number.isFinite(threshold))) {
    errors.threshold = isShare ? 'Enter a percentage above 0 and below 100.' : 'Enter a number of milliseconds above 0.'
  }
  if (!isWhole(minRequests, 0, INT32_MAX)) errors.minRequests = 'Enter a whole number, 0 or more.'
  if (!isWhole(windows, WINDOWS_MIN, WINDOWS_MAX)) {
    errors.windows = `Enter a whole number from ${WINDOWS_MIN} to ${WINDOWS_MAX}.`
  }
  if (Object.keys(errors).length > 0) return { errors }
  return { request: { threshold: isShare ? tidy(threshold / 100) : threshold, minRequests, windows, enabled: form.enabled } }
}
