import { useQueryClient } from '@tanstack/react-query'
import { Activity, GitBranch, History, Server, Undo2 } from 'lucide-react'
import { useMemo } from 'react'
import { Link } from 'react-router'
import { useListServiceDeployments } from '@/api/generated/deployments/deployments'
import { useGetIncidentRemediations, useListIncidents } from '@/api/generated/incidents/incidents'
import type { EnvironmentStatus, Remediation } from '@/api/generated/model'
import { useGetRemediationPipeline } from '@/api/generated/remediations/remediations'
import { ApiError } from '@/api/http'
import { LiveIndicator } from '@/components/LiveStatus'
import { useIncidentTimeline } from '@/features/investigation/use-incident-timeline'
import { byDeliveryOrder } from '@/lib/environments'
import { isActive, LATEST_SEARCH_INCIDENTS } from '@/lib/incident-state'
import { invalidatePaths } from '@/lib/query-paths'
import { REFRESH_MS } from '@/lib/refresh'
import { usingMockData, type CreateStream } from '@/realtime/app-incident-stream'
import QueryPanel from '../../components/QueryPanel'
import Section, { sectionIconClass } from '../../components/Section'
import { newestFirst } from './deployment-order'
import EnvironmentCard from './EnvironmentCard'
import HistoryTable from './HistoryTable'
import { safeHttpsUrl } from '@/lib/links'
import { buildStages } from './pipeline'
import PipelineBody from './PipelineBody'
import ProposeRollback from './ProposeRollback'
import RecoveryCheck from './RecoveryCheck'
import RollbackPanel, { RollbackProgress } from './RollbackPanel'
import { useRefreshOnEvents } from './use-refresh-on-events'

/** An approved rollback that has not arrived yet. */
const isRollingBack = ({ rollback }: Remediation) => rollback?.status === 'Approved' || rollback?.status === 'Dispatched'

/**
 * One service: its environments, pipeline, recovery checks, rollback and history. The hub pushes incident events
 * only: a deployment recorded outside an incident, a verdict or a finished rollback changes without one. So this
 * also reads, faster while something is moving.
 */
export default function ServiceDeployments({
  serviceId,
  serviceName,
  environments,
  createStream,
}: {
  serviceId: string
  serviceName: string
  environments: EnvironmentStatus[]
  createStream?: CreateStream
}) {
  // The list is newest first, so this is the service's latest incident.
  const incidents = useListIncidents(
    { serviceId, pageSize: LATEST_SEARCH_INCIDENTS },
    { query: { refetchInterval: REFRESH_MS.idle } },
  )
  const incident = incidents.data?.items[0]
  const incidentId = incident?.id ?? ''
  // The API attaches a rollback to the newest open incident, which can be older than the latest one.
  const rollbackIncidentId = (incidents.data?.items.find(({ state }) => isActive(state)) ?? incident)?.id ?? ''
  const remediationsQuery = (id: string) => ({
    query: {
      enabled: id !== '',
      refetchInterval: ({ state }: { state: { data?: Remediation[] } }) =>
        state.data?.some(isRollingBack) ? REFRESH_MS.moving : REFRESH_MS.idle,
    },
  })
  const remediations = useGetIncidentRemediations(incidentId, remediationsQuery(incidentId))
  const rollbackRemediations = useGetIncidentRemediations(rollbackIncidentId, remediationsQuery(rollbackIncidentId))
  const rollingBack = rollbackRemediations.data?.some(isRollingBack) ?? false
  const deployments = useListServiceDeployments(serviceId, undefined, {
    query: {
      refetchInterval: ({ state }) =>
        rollingBack || state.data?.some((d) => d.status === 'InProgress') ? REFRESH_MS.moving : REFRESH_MS.idle,
    },
  })
  const fix = useMemo(
    () => (remediations.data ?? []).filter((r) => r.kind === 'CodePatch').sort((a, b) => b.attempt - a.attempt)[0],
    [remediations.data],
  )
  const pipeline = useGetRemediationPipeline(fix?.id ?? '', { query: { enabled: fix !== undefined } })
  const { events, status } = useIncidentTimeline(incidentId, incident?.id, createStream)
  useRefreshOnEvents(events, { incidentId, fixId: fix?.id })

  const mock = usingMockData()
  const pipelineMissing = pipeline.error instanceof ApiError && pipeline.error.isNotFound
  const stages = buildStages({ runs: pipeline.data?.runs, events, restIsCurrent: !mock })

  const queryClient = useQueryClient()
  // A proposal can open an incident of its own, so the incident list is read again too.
  const showProposal = () => void invalidatePaths(queryClient, '/incidents')

  const rollbacks = (rollbackRemediations.data ?? [])
    .filter((r) => r.kind === 'Rollback')
    .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))
  const proposed = rollbacks.find((r) => r.status === 'Proposed')
  const latestRollback = proposed ?? rollbacks[0]
  const rollbacksKnown =
    incidents.data !== undefined && (rollbackIncidentId === '' || rollbackRemediations.data !== undefined)

  const sortedEnvs = [...environments].sort(byDeliveryOrder)

  return (
    <div className="space-y-4">
      <p className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
        <span>
          Service <span className="font-medium text-foreground">{serviceName}</span>
        </span>
        {incident ? (
          <span>
            · Latest incident{' '}
            <Link to={`/incidents/${incident.key}`} className="underline underline-offset-4">
              {incident.key}
            </Link>
          </span>
        ) : null}
        {incident ? <LiveIndicator status={status} /> : null}
      </p>

      <Section title="Environments" icon={<Server className={sectionIconClass} aria-hidden="true" />}>
        <ul aria-label="Environments" className="grid gap-3 sm:grid-cols-2">
          {sortedEnvs.map((env) => (
            <EnvironmentCard key={env.id} env={env} />
          ))}
        </ul>
        {deployments.data && rollbacksKnown && !proposed && !rollingBack ? (
          <div className="mt-4">
            <ProposeRollback
              serviceId={serviceId}
              environments={sortedEnvs}
              deployments={deployments.data}
              onProposed={showProposal}
            />
          </div>
        ) : null}
      </Section>

      {latestRollback ? (
        <Section
          title="Rollback"
          icon={<Undo2 className={sectionIconClass} aria-hidden="true" />}
          tone={proposed ? 'action' : 'neutral'}
        >
          {proposed ? (
            <RollbackPanel key={proposed.id} rollback={proposed} />
          ) : (
            <RollbackProgress rollback={latestRollback} />
          )}
        </Section>
      ) : null}

      <div className="grid items-start gap-4 lg:grid-cols-2">
        <Section title="Pipeline" icon={<GitBranch className={sectionIconClass} aria-hidden="true" />} className="min-w-0">
          <PipelineBody
            incidentKnown={incidents.data !== undefined}
            incidentKey={incident?.key}
            fixKnown={incidentId === '' || remediations.data !== undefined}
            hasFix={fix !== undefined}
            pipeline={pipeline}
            pipelineMissing={pipelineMissing}
            stages={stages}
            pullRequestUrl={pipeline.data?.pullRequest ? safeHttpsUrl(pipeline.data.pullRequest.url) : null}
            pullRequestNumber={pipeline.data?.pullRequest?.number}
            errors={[
              incidents.isError ? { name: 'incidents', retry: () => void incidents.refetch() } : null,
              remediations.isError ? { name: 'the incident fixes', retry: () => void remediations.refetch() } : null,
            ]}
          />
        </Section>

        <Section title="Recovery check" icon={<Activity className={sectionIconClass} aria-hidden="true" />} className="min-w-0">
          <QueryPanel name="deployments" query={deployments}>
            {(items) => (
              <div className="space-y-5">
                {sortedEnvs.map((env) => {
                  const latest = items.filter((d) => d.environment === env.name).sort(newestFirst)[0]
                  return (
                    <div key={env.id} className="space-y-2">
                      <h3 className="text-sm font-medium capitalize">{env.name}</h3>
                      {latest ? (
                        <RecoveryCheck deployment={latest} />
                      ) : (
                        <p className="text-sm text-muted-foreground">No deployment recorded in {env.name}.</p>
                      )}
                    </div>
                  )
                })}
              </div>
            )}
          </QueryPanel>
        </Section>
      </div>

      <Section title="Deployment history" icon={<History className={sectionIconClass} aria-hidden="true" />}>
        <QueryPanel name="deployments" query={deployments}>
          {(items) => <HistoryTable deployments={items} serviceName={serviceName} />}
        </QueryPanel>
      </Section>
    </div>
  )
}
