import { ShieldCheck } from 'lucide-react'
import { screens } from '@/lib/precinct'
import { useQuery } from '@tanstack/react-query'
import { useListEnvironments } from '@/api/generated/system/system'
import { Card } from '@/components/ui/card'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { usingMockData, type CreateStream } from '@/realtime/app-incident-stream'
import { LiveIndicator, SimulatedTag } from '@/components/LiveStatus'
import { allIncidentsQueryKey, fetchAllIncidents } from './incident-summary'
import { CaseLists, CaseStats } from './IncidentOverview'
import ServiceOverview from './ServiceOverview'
import { useOverviewLiveUpdates } from './use-overview-live-updates'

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
      <PageHeader title={screens.overview.title}>
        <div className="flex items-center gap-2">
          {incidents.data ? <LiveIndicator status={liveStatus} /> : null}
          {usingMockData() ? <SimulatedTag /> : null}
        </div>
      </PageHeader>
      <div className="space-y-6">
        {/* Headline counts first; the Critical active tile carries the siren when anything is critical. */}
        <section aria-label="Incident counts" className="space-y-4">
          <QueryPanel name="incidents" query={incidents}>
            {(data) => (
              <>
                <CaseStats incidents={data} />
                {data.length === 0 ? (
                  <Card tone="none" className="flex items-center gap-3 p-4 text-sm text-muted-foreground">
                    <ShieldCheck className="size-5 text-status-healthy" aria-hidden="true" />
                    All quiet on the beat. No incidents recorded yet.
                  </Card>
                ) : null}
              </>
            )}
          </QueryPanel>
        </section>
        <section aria-label="Service status">
          <QueryPanel name="services" query={environments}>
            {(data) => {
              const services = new Map(data.map((item) => [item.serviceId, item.serviceName]))
              if (services.size === 0) {
                return <Card tone="none" className="p-6 text-sm text-muted-foreground">No services on patrol yet.</Card>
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
        {incidents.data && incidents.data.length > 0 ? (
          <section aria-label="Cases">
            <CaseLists incidents={incidents.data} />
          </section>
        ) : null}
      </div>
    </section>
  )
}
