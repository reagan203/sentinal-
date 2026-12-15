import { useQuery } from '@tanstack/react-query'
import { useListEnvironments } from '@/api/generated/system/system'
import { Badge } from '@/components/ui/badge'
import { Card } from '@/components/ui/card'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { FALLBACK_REFRESH_MS, usingMockData, type CreateStream, type LiveStatus } from '@/realtime/app-incident-stream'
import { allIncidentsQueryKey, fetchAllIncidents } from './incident-summary'
import IncidentOverview from './IncidentOverview'
import ServiceOverview from './ServiceOverview'
import { useOverviewLiveUpdates } from './use-overview-live-updates'

const liveLabels: Record<LiveStatus, string> = {
  connecting: 'Connecting to live updates…',
  live: 'Live updates on',
  unavailable: `Live updates unavailable, refreshing every ${FALLBACK_REFRESH_MS / 1000} s`,
}

interface OverviewPageProps {
  /** Replaces the incident stream (tests). Must be a stable function. */
  createStream?: CreateStream
}

export default function OverviewPage({ createStream }: OverviewPageProps) {
  const incidents = useQuery({
    queryKey: allIncidentsQueryKey,
    queryFn: ({ signal }) => fetchAllIncidents(signal),
  })
  const environments = useListEnvironments()
  const liveStatus = useOverviewLiveUpdates(incidents.data !== undefined, createStream)

  return (
    <section>
      <PageHeader
        title="Overview"
        description="Service health, active incidents and error-rate trends across monitored environments."
      >
        <div className="flex flex-wrap gap-2">
          {incidents.data ? <Badge variant="outline">{liveLabels[liveStatus]}</Badge> : null}
          {usingMockData() ? <Badge variant="secondary">Mock data: INC-1042 replay</Badge> : null}
        </div>
      </PageHeader>
      <div className="space-y-8">
        <section aria-labelledby="incidents-heading">
          <h2 id="incidents-heading" className="mb-3 text-lg font-semibold">
            Incidents
          </h2>
          <QueryPanel name="incidents" query={incidents}>
            {(data) => <IncidentOverview incidents={data} />}
          </QueryPanel>
        </section>
        <section aria-labelledby="services-heading">
          <h2 id="services-heading" className="mb-3 text-lg font-semibold">
            Services
          </h2>
          <QueryPanel name="services" query={environments}>
            {(data) => {
              const services = new Map(data.map((item) => [item.serviceId, item.serviceName]))
              if (services.size === 0) {
                return <Card className="p-6 text-sm text-muted-foreground">No monitored services yet.</Card>
              }
              return (
                <div className="space-y-4">
                  {[...services].map(([id, name]) => (
                    <ServiceOverview key={id} serviceId={id} serviceName={name} />
                  ))}
                </div>
              )
            }}
          </QueryPanel>
        </section>
      </div>
    </section>
  )
}
