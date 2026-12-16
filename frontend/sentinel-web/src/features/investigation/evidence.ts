import type { Evidence, EvidenceType } from '@/api/generated/model'

export const evidenceLabels: Record<EvidenceType, string> = {
  Metric: 'Metrics',
  Log: 'Logs',
  Trace: 'Traces',
  Deployment: 'Deployments',
  Commit: 'Commits',
  CodeRef: 'Code references',
}
const typeOrder = Object.keys(evidenceLabels) as EvidenceType[]

/** One group per evidence type that has items, in a fixed order; items oldest first. */
export function groupEvidence(evidence: readonly Evidence[]): { type: EvidenceType; items: Evidence[] }[] {
  return typeOrder
    .map((type) => ({
      type,
      items: evidence
        .filter((item) => item.type === type)
        .sort((a, b) => Date.parse(a.observedAt) - Date.parse(b.observedAt)),
    }))
    .filter((group) => group.items.length > 0)
}

/** The content's own summary when it has one. Content is free-form JSON, so it may not. */
export function evidenceTitle({ content, type, source }: Evidence): string {
  return typeof content.summary === 'string' && content.summary !== '' ? content.summary : `${type} from ${source}`
}

/** The rest of the content, as text. */
export function evidenceDetails({ content }: Evidence): [name: string, value: string][] {
  return Object.entries(content)
    .filter(([name, value]) => name !== 'summary' && value !== null && value !== undefined)
    .map(([name, value]) => [name, typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value)])
}

export const evidenceElementId = (id: string) => `evidence-${id}`
