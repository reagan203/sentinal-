import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'
import { ApprovalActions } from '@/auth/ApprovalActions'

export default function DeploymentsPage() {
  return (
    <section>
      <PageHeader
        title={screens.deployments.title}
      />
      <PlaceholderPanel>
        Pipeline stages, environment status and the before/after chart will render here (UI-09).
      </PlaceholderPanel>
      <div className="mt-4">
        <ApprovalActions actions={['rollback']} pendingNote="Rollback is wired in UI-09." />
      </div>
    </section>
  )
}
