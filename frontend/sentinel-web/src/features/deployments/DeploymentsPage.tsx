import { useQueryClient, type QueryKey } from '@tanstack/react-query'
import { Activity, ExternalLink, GitBranch, History, Server, Undo2 } from 'lucide-react'
import { useEffect, useId, useMemo, useRef, type ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useGetDeploymentVerification, useListServiceDeployments } from '@/api/generated/deployments/deployments'
import { useGetIncidentRemediations, useListIncidents } from '@/api/generated/incidents/incidents'
import type { Deployment, EnvironmentStatus, HealthStatus, Remediation } from '@/api/generated/model'
import { useGetRemediationPipeline } from '@/api/generated/remediations/remediations'
import { useListEnvironments } from '@/api/generated/system/system'
import { ApiError } from '@/api/http'
import { LiveIndicator, SimulatedTag } from '@/components/LiveStatus'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle, type CardTone } from '@/components/ui/card'
import { LATEST_SEARCH_INCIDENTS } from '@/features/investigation/latest'
import { useIncidentTimeline } from '@/features/investigation/use-incident-timeline'
import { formatDateTime } from '@/lib/format'
import { isActive } from '@/lib/incident-state'
import { screens } from '@/lib/precinct'
import { servicesOf } from '@/lib/services'
import { usingMockData, type CreateStream } from '@/realtime/app-incident-stream'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { buildStages, isWaitingForApproval, safeHttpsUrl, stageStatus, type Stage } from './pipeline'
import ProposeRollback from './ProposeRollback'
import RollbackPanel, { RollbackProgress } from './RollbackPanel'
import VerificationPanel from './VerificationPanel'

interface DeploymentsPageProps {
  /** Replaces the incident stream (tests). Must be a stable function. */
  createStream?: CreateStream
}

const iconClass = 'size-4 text-shift-accent'

/**
 * The hub pushes incident events only: a deployment recorded outside an incident, a verdict or a
 * finished rollback changes without one. So the page also reads, faster while something is moving.
 */
const IDLE_REFRESH_MS = 15_000
const MOVING_REFRESH_MS = 5_000

const healthVariant: Record<HealthStatus, 'healthy' | 'degraded' | 'critical' | 'outline'> = {
  Unknown: 'outline',
  Healthy: 'healthy',
  Degraded: 'degraded',
  Critical: 'critical',
}

/** A card whose title is a real h2, so the page has a heading outline under its h1. */
function Section({
  title,
  icon,
  tone = 'neutral',
  children,
  className,
}: {
  title: string
  icon: ReactNode
  tone?: CardTone
  children: ReactNode
  className?: string
}) {
  return (
    <Card tone={tone} className={className}>
      <CardHeader>
        <CardTitle>
          <h2 className="flex items-center gap-2 text-base">
            {icon}
            {title}
          </h2>
        </CardTitle>
      </CardHeader>
      <CardContent>{children}</CardContent>
    </Card>
  )
}

/**
 * Deployments (UI-09): environment status, the live pipeline, before/after verification, a proposed
 * rollback and the deployment history for one service. `?service=<serviceId>` picks the service;
 * deployments are per service in the API (GET /services/{id}/deployments).
 */
export default function DeploymentsPage({ createStream }: DeploymentsPageProps) {
  const environments = useListEnvironments({ query: { refetchInterval: IDLE_REFRESH_MS } })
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

/** An approved rollback that has not arrived yet. */
const isRollingBack = ({ rollback }: Remediation) => rollback?.status === 'Approved' || rollback?.status === 'Dispatched'

const byStartDesc = <T extends { startedAt: string }>(a: T, b: T) => Date.parse(b.startedAt) - Date.parse(a.startedAt)
const envOrder = (name: string) => (name === 'staging' ? 0 : name === 'production' ? 1 : 2)

function ServiceDeployments({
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
    { query: { refetchInterval: IDLE_REFRESH_MS } },
  )
  const incident = incidents.data?.items[0]
  const incidentId = incident?.id ?? ''
  // The API attaches a rollback to the newest open incident, which can be older than the latest one.
  const rollbackIncidentId = (incidents.data?.items.find(({ state }) => isActive(state)) ?? incident)?.id ?? ''
  const remediationsQuery = (id: string) => ({
    query: {
      enabled: id !== '',
      refetchInterval: ({ state }: { state: { data?: Remediation[] } }) =>
        state.data?.some(isRollingBack) ? MOVING_REFRESH_MS : IDLE_REFRESH_MS,
    },
  })
  const remediations = useGetIncidentRemediations(incidentId, remediationsQuery(incidentId))
  const rollbackRemediations = useGetIncidentRemediations(rollbackIncidentId, remediationsQuery(rollbackIncidentId))
  const rollingBack = rollbackRemediations.data?.some(isRollingBack) ?? false
  const deployments = useListServiceDeployments(serviceId, undefined, {
    query: {
      refetchInterval: ({ state }) =>
        rollingBack || state.data?.some((d) => d.status === 'InProgress') ? MOVING_REFRESH_MS : IDLE_REFRESH_MS,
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
  const showProposal = () =>
    void queryClient.invalidateQueries({
      predicate: ({ queryKey }: { queryKey: QueryKey }) =>
        typeof queryKey[0] === 'string' && queryKey[0].startsWith('/incidents'),
    })

  const rollbacks = (rollbackRemediations.data ?? [])
    .filter((r) => r.kind === 'Rollback')
    .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))
  const proposed = rollbacks.find((r) => r.status === 'Proposed')
  const latestRollback = proposed ?? rollbacks[0]
  const rollbacksKnown =
    incidents.data !== undefined && (rollbackIncidentId === '' || rollbackRemediations.data !== undefined)

  const sortedEnvs = [...environments].sort((a, b) => envOrder(a.name) - envOrder(b.name))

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

      <Section title="Environments" icon={<Server className={iconClass} aria-hidden="true" />}>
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
          icon={<Undo2 className={iconClass} aria-hidden="true" />}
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
        <Section title="Pipeline" icon={<GitBranch className={iconClass} aria-hidden="true" />} className="min-w-0">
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

        <Section title="Recovery check" icon={<Activity className={iconClass} aria-hidden="true" />} className="min-w-0">
          <QueryPanel name="deployments" query={deployments}>
            {(items) => (
              <div className="space-y-5">
                {sortedEnvs.map((env) => {
                  const latest = items.filter((d) => d.environment === env.name).sort(byStartDesc)[0]
                  return (
                    <div key={env.id} className="space-y-2">
                      <h3 className="text-sm font-medium capitalize">{env.name}</h3>
                      {latest ? (
                        <VerificationBlock deployment={latest} />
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

      <Section title="Deployment history" icon={<History className={iconClass} aria-hidden="true" />}>
        <QueryPanel name="deployments" query={deployments}>
          {(items) => <HistoryTable deployments={items} serviceName={serviceName} />}
        </QueryPanel>
      </Section>
    </div>
  )
}

/** REST is the source of truth: an event that says something changed refetches it. */
function useRefreshOnEvents(
  events: readonly IncidentEventEnvelope[],
  { incidentId, fixId }: { incidentId: string; fixId: string | undefined },
) {
  const queryClient = useQueryClient()
  const handled = useRef(new Set<number>())
  useEffect(() => {
    const prefixes = new Set<string>()
    for (const event of events) {
      if (handled.current.has(event.sequence)) continue
      handled.current.add(event.sequence)
      switch (event.type) {
        case 'PipelineStageChanged':
        case 'PullRequestOpened':
          if (fixId) prefixes.add(`/remediations/${fixId}/pipeline`)
          break
        case 'DeploymentRecorded':
          prefixes.add('/services/').add('/environments')
          break
        case 'DeploymentVerified':
          prefixes.add(`/deployments/${event.payload.deploymentId}`)
          break
        case 'ApprovalRequired':
        case 'ApprovalRecorded':
        case 'RollbackTriggered':
          if (incidentId) prefixes.add(`/incidents/${incidentId}/remediations`)
          break
      }
    }
    if (prefixes.size === 0) return
    void queryClient.invalidateQueries({
      predicate: ({ queryKey }: { queryKey: QueryKey }) => {
        const path = typeof queryKey[0] === 'string' ? queryKey[0] : ''
        return [...prefixes].some((prefix) => path.startsWith(prefix))
      },
    })
  }, [events, incidentId, fixId, queryClient])
}

function EnvironmentCard({ env }: { env: EnvironmentStatus }) {
  return (
    <li className="min-w-0 rounded-md border p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-medium capitalize">{env.name}</h3>
        <Badge variant={healthVariant[env.health] ?? 'outline'}>
          <span className="sr-only">Health: </span>
          {env.health === 'Unknown' ? 'No data' : env.health}
        </Badge>
      </div>
      <dl className="mt-2 grid grid-cols-2 gap-x-4 gap-y-2">
        <div className="min-w-0">
          <dt className="text-xs text-muted-foreground">Version</dt>
          <dd className="font-mono [overflow-wrap:anywhere]">{env.currentVersion ?? 'Not deployed'}</dd>
        </div>
        <div className="min-w-0">
          <dt className="text-xs text-muted-foreground">Commit</dt>
          <dd className="font-mono [overflow-wrap:anywhere]">{env.currentCommitSha ?? 'None'}</dd>
        </div>
        <div className="col-span-2 min-w-0">
          <dt className="text-xs text-muted-foreground">Last deployed</dt>
          <dd>{env.lastDeployedAt ? formatDateTime(env.lastDeployedAt) : 'Never'}</dd>
        </div>
      </dl>
      <p className="mt-2 text-xs text-muted-foreground">
        {env.requiresApproval ? 'Deploys need a reviewer in GitHub.' : 'Deploys without a reviewer.'}
      </p>
    </li>
  )
}

interface PipelineBodyProps {
  incidentKnown: boolean
  incidentKey: string | undefined
  fixKnown: boolean
  hasFix: boolean
  pipeline: { data: unknown; isError: boolean; isFetching: boolean; refetch: () => unknown }
  pipelineMissing: boolean
  stages: Stage[]
  pullRequestUrl: string | null
  pullRequestNumber: number | undefined
  errors: ({ name: string; retry: () => void } | null)[]
}

function PipelineBody(props: PipelineBodyProps) {
  const failed = props.errors.filter((e) => e !== null)
  if (failed.length > 0) {
    return (
      <div className="space-y-2">
        {failed.map((error) => (
          <div key={error.name} role="alert" className="flex flex-wrap items-center gap-3 text-sm">
            <p>Could not load {error.name}.</p>
            <Button variant="outline" size="sm" onClick={error.retry}>
              Retry
            </Button>
          </div>
        ))}
      </div>
    )
  }
  if (!props.incidentKnown || !props.fixKnown) {
    return (
      <div role="status">
        <span className="sr-only">Loading pipeline…</span>
        <div className="h-16 animate-pulse rounded-md bg-muted/70 motion-reduce:animate-none" aria-hidden="true" />
      </div>
    )
  }
  if (!props.incidentKey) {
    return <p className="text-sm text-muted-foreground">No incident for this service, so no fix pipeline has run.</p>
  }
  if (!props.hasFix) {
    return <p className="text-sm text-muted-foreground">No fix has been proposed for {props.incidentKey} yet.</p>
  }
  if (props.pipeline.isError && !props.pipelineMissing && props.stages.length === 0) {
    return (
      <QueryPanel name="pipeline" query={props.pipeline}>
        {() => null}
      </QueryPanel>
    )
  }
  if (props.pipeline.data === undefined && !props.pipelineMissing && props.stages.length === 0) {
    return (
      <div role="status">
        <span className="sr-only">Loading pipeline…</span>
        <div className="h-16 animate-pulse rounded-md bg-muted/70 motion-reduce:animate-none" aria-hidden="true" />
      </div>
    )
  }
  return (
    <div className="space-y-3">
      {props.pullRequestNumber !== undefined ? (
        <p className="text-sm">
          {props.pullRequestUrl ? (
            <a
              href={props.pullRequestUrl}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex items-center gap-1 underline underline-offset-4"
            >
              Pull request #{props.pullRequestNumber}
              <ExternalLink className="size-3" aria-hidden="true" />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>
          ) : (
            <>Pull request #{props.pullRequestNumber}</>
          )}
        </p>
      ) : null}
      {props.stages.length === 0 ? (
        <p className="text-sm text-muted-foreground">No pipeline stages reported yet.</p>
      ) : (
        <ol aria-label="Pipeline stages" className="space-y-2">
          {props.stages.map((stage) => (
            <StageItem key={stage.key} stage={stage} />
          ))}
        </ol>
      )}
    </div>
  )
}

function StageItem({ stage }: { stage: Stage }) {
  const { label, tone } = stageStatus(stage)
  const waiting = isWaitingForApproval(stage)
  const href = waiting ? safeHttpsUrl(stage.url) : null
  return (
    // A waiting stage is marked by its border only: a tinted row under the tinted degraded badge
    // fails text contrast in the day theme (axe color-contrast, UI-09 browser check).
    <li
      data-waiting={waiting || undefined}
      className={waiting ? 'rounded-md border-2 border-status-degraded/60 p-3 text-sm' : 'rounded-md border p-3 text-sm'}
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="min-w-0 font-mono text-xs [overflow-wrap:anywhere]">
          {stage.workflow}
          {stage.job ? ` · ${stage.job}` : ''}
        </span>
        <Badge variant={tone}>
          <span className="sr-only">Status: </span>
          {label}
        </Badge>
      </div>
      {waiting ? (
        <p className="mt-2">
          Waiting for approval in GitHub.{' '}
          {href ? (
            <a
              href={href}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex items-center gap-1 font-medium underline underline-offset-4"
            >
              Review the deployment in GitHub
              <ExternalLink className="size-3" aria-hidden="true" />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>
          ) : (
            <span className="text-muted-foreground">GitHub did not provide a link.</span>
          )}
        </p>
      ) : null}
    </li>
  )
}

function VerificationBlock({ deployment }: { deployment: Deployment }) {
  // Pending until the post-deploy window has passed; a verdict is stored once and never changes.
  const verification = useGetDeploymentVerification(deployment.id, {
    query: { refetchInterval: ({ state }) => (state.data?.result === 'Pending' ? MOVING_REFRESH_MS : false) },
  })
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        Version <span className="font-mono">{deployment.version}</span>, deployed {formatDateTime(deployment.startedAt)}
      </p>
      <QueryPanel name={`the ${deployment.environment} verification`} query={verification}>
        {(data) => <VerificationPanel verification={data} version={deployment.version} />}
      </QueryPanel>
    </div>
  )
}

const statusVariant: Record<Deployment['status'], 'healthy' | 'critical' | 'secondary'> = {
  Succeeded: 'healthy',
  Failed: 'critical',
  InProgress: 'secondary',
}
const statusText: Record<Deployment['status'], string> = {
  Succeeded: 'Succeeded',
  Failed: 'Failed',
  InProgress: 'In progress',
}

function HistoryTable({ deployments, serviceName }: { deployments: Deployment[]; serviceName: string }) {
  const headingId = useId()
  if (deployments.length === 0) {
    return <p className="text-sm text-muted-foreground">No deployments recorded for {serviceName}.</p>
  }
  const rows = [...deployments].sort(byStartDesc)
  return (
    <div tabIndex={0} role="group" aria-labelledby={headingId} className="overflow-x-auto rounded-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
      <table className="w-full min-w-[40rem] text-left text-sm">
        <caption id={headingId} className="sr-only">
          Deployments of {serviceName}, newest first
        </caption>
        <thead>
          <tr className="text-xs text-muted-foreground">
            {['Version', 'Environment', 'Type', 'Status', 'Commit', 'Started', 'Finished'].map((h) => (
              <th key={h} scope="col" className="py-1.5 pr-3 font-medium">
                {h}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((d) => (
            <tr key={d.id} className="border-t">
              <th scope="row" className="py-2 pr-3 font-mono font-medium">
                {d.version}
              </th>
              <td className="py-2 pr-3 capitalize">{d.environment}</td>
              <td className="py-2 pr-3">{d.type}</td>
              <td className="py-2 pr-3">
                <Badge variant={statusVariant[d.status]}>{statusText[d.status]}</Badge>
              </td>
              <td className="py-2 pr-3 font-mono">{d.commitSha}</td>
              <td className="py-2 pr-3 whitespace-nowrap">{formatDateTime(d.startedAt)}</td>
              <td className="py-2 whitespace-nowrap">{d.finishedAt ? formatDateTime(d.finishedAt) : 'Running'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
