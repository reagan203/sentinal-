import type { Finding } from '@/api/generated/model'

/** The contract requires a confidence; the panel still copes without one rather than inventing it. */
export type ScoredFinding = Omit<Finding, 'confidence'> & { confidence?: number | null }

/** Highest confidence first; findings without a confidence go last. Ties keep their order. */
export function rankByConfidence(findings: readonly ScoredFinding[]): ScoredFinding[] {
  return [...findings].sort((a, b) => (b.confidence ?? -1) - (a.confidence ?? -1))
}
