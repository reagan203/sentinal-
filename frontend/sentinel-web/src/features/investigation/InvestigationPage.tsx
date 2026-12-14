import { useParams } from 'react-router'
import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'
import { Badge } from '@/components/ui/badge'

export default function InvestigationPage() {
  const { incidentId } = useParams()

  return (
    <section>
      <PageHeader
        title="Investigation"
        description="Live incident timeline, collected evidence and ranked root-cause hypotheses."
      >
        <Badge variant="outline" className="font-mono">
          Incident
          <span className="text-primary">{incidentId ?? 'unknown'}</span>
        </Badge>
      </PageHeader>
      <PlaceholderPanel>
        Timeline, evidence panel and hypotheses will render here (UI-05).
      </PlaceholderPanel>
    </section>
  )
}
