import { useId, useMemo } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useListEnvironments } from '@/api/generated/system/system'
import { SimulatedTag } from '@/components/LiveStatus'
import { Card } from '@/components/ui/card'
import { screens } from '@/lib/precinct'
import { REFRESH_MS } from '@/lib/refresh'
import { servicesOf } from '@/lib/services'
import { usingMockData, type CreateStream } from '@/realtime/app-incident-stream'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import ServiceDeployments from './ServiceDeployments'

interface DeploymentsPageProps {
  /** Replaces the incident stream (tests). Must be a stable function. */
  createStream?: CreateStream
}

/**
 * Deployments (UI-09): environment status, the live pipeline, before/after verification, a proposed
 * rollback and the deployment history for one service. `?service=<serviceId>` picks the service;
 * deployments are per service in the API (GET /services/{id}/deployments).
 */
export default function DeploymentsPage({ createStream }: DeploymentsPageProps) {
  const environments = useListEnvironments({ query: { refetchInterval: REFRESH_MS.idle } })
  const [params, setParams] = useSearchParams()
  const requested = params.get('service')
  const selectId = useId()

  const services = useMemo(() => servicesOf(environments.data ?? []), [environments.data])
  const selected = requested ? services.find((s) => s.id === requested) : services[0]

  return (
    <section>
      <PageHeader title={screens.deployments.title}>
        <div className="flex flex-wrap items-center gap-2">
          {services.length > 1 ? (
            <div className="flex items-center gap-2 text-sm">
              <label htmlFor={selectId} className="text-muted-foreground">
                Service
              </label>
              <select
                id={selectId}
                value={selected?.id ?? ''}
                onChange={(event) => setParams({ service: event.target.value })}
                className="h-8 rounded-md border bg-background px-2 text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                {services.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
              </select>
            </div>
          ) : null}
          {usingMockData() ? <SimulatedTag /> : null}
        </div>
      </PageHeader>

      <QueryPanel name="environments" query={environments}>
        {(envs) => {
          if (envs.length === 0) {
            return (
              <Card tone="none" className="p-6">
                <h2 className="text-lg font-semibold">No services yet</h2>
                <p className="mt-1 text-sm text-muted-foreground">
                  No service has a staging or production environment, so there is nothing deployed.
                </p>
              </Card>
            )
          }
          if (!selected) {
            return (
              <Card tone="none" className="p-6">
                <h2 className="text-lg font-semibold">Service not found</h2>
                <p className="mt-1 text-sm text-muted-foreground">No service with environments has this id.</p>
                <Link to="/deployments" className="mt-3 inline-block text-sm underline underline-offset-4">
                  Show all deployments
                </Link>
              </Card>
            )
          }
          return (
            <ServiceDeployments
              key={selected.id}
              serviceId={selected.id}
              serviceName={selected.name}
              environments={envs.filter((env) => env.serviceId === selected.id)}
              createStream={createStream}
            />
          )
        }}
      </QueryPanel>
    </section>
  )
}
