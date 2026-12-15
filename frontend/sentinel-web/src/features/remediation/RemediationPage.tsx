import { useParams } from 'react-router'
import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'
import { Badge } from '@/components/ui/badge'
import { ApprovalActions } from '@/auth/ApprovalActions'

export default function RemediationPage() {
  const { remediationId } = useParams()

  return (
    <section>
      <PageHeader
        title="Remediation"
        description="Proposed fix with a unified diff, sandbox test results and the approval decision."
      >
        <Badge variant="outline" className="font-mono">
          Remediation
          <span className="text-primary">{remediationId ?? 'unknown'}</span>
        </Badge>
      </PageHeader>
      <PlaceholderPanel>
        Diff viewer, test results and approve/reject controls will render here (UI-08).
      </PlaceholderPanel>
      <div className="mt-4">
        <ApprovalActions actions={['approve', 'reject']} pendingNote="Decisions are wired in UI-08." />
      </div>
    </section>
  )
}
