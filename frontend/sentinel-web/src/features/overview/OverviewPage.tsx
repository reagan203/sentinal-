import { ShieldCheck } from 'lucide-react'
import { Link } from 'react-router'
import { screens } from '@/lib/precinct'
import { useQuery } from '@tanstack/react-query'
import { useListEnvironments } from '@/api/generated/system/system'
import { Card } from '@/components/ui/card'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import type { CreateStream } from '@/realtime/app-incident-stream'
import { LiveIndicator } from '@/components/LiveStatus'
import ReportIncident from '@/features/investigation/ReportIncident'
import { servicesOf } from '@/lib/services'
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
        <div className="flex flex-wrap items-center gap-3">
          {incidents.data ? <LiveIndicator status={liveStatus} /> : null}
          {environments.data ? <ReportIncident services={servicesOf(environments.data)} /> : null}
        </div>
      </PageHeader>
      <div className="space-y-6">
        {/* Headline counts first; the Critical active tile carries the siren when anything is critical. */}
        {/* Each section has a heading (hidden: the layout already shows what it is), so screen
            reader users can move between them by heading as well as by landmark. */}
        <section aria-labelledby="overview-counts" className="space-y-4">
          <h2 id="overview-counts" className="sr-only">Incident counts</h2>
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
        <section aria-labelledby="overview-services">
          <h2 id="overview-services" className="sr-only">Service status</h2>
          <QueryPanel name="services" query={environments}>
            {(data) => {
              const services = servicesOf(data)
              if (services.length === 0) {
                return (
                  <Card tone="none" className="p-6 text-sm text-muted-foreground">
                    No services on patrol yet.{' '}
                    <Link to="/services" className="text-shift-accent underline-offset-4 hover:underline">
                      Set up a service
                    </Link>
                  </Card>
                )
              }
              return (
                <div className="space-y-4">
                  {services.map(({ id, name }) => (
                    <ServiceOverview key={id} serviceId={id} serviceName={name} />
                  ))}
                </div>
              )
            }}
          </QueryPanel>
        </section>
        {incidents.data && incidents.data.length > 0 ? (
          <section aria-labelledby="overview-cases">
            <h2 id="overview-cases" className="sr-only">Cases</h2>
            <CaseLists incidents={incidents.data} />
          </section>
        ) : null}
      </div>
    </section>
  )
}
