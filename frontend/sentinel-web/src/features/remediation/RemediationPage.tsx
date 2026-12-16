import { FileDiff, FlaskConical, Gavel, Wrench } from 'lucide-react'
import { useMemo, type ReactNode } from 'react'
import { Link, useParams } from 'react-router'
import { useGetIncident, useGetIncidentRemediations } from '@/api/generated/incidents/incidents'
import type { Remediation } from '@/api/generated/model'
import {
  getRemediationDiff,
  useGetRemediation,
  useGetRemediationDiff,
  useGetRemediationValidation,
} from '@/api/generated/remediations/remediations'
import { ApiError } from '@/api/http'
import { SimulatedTag } from '@/components/LiveStatus'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle, type CardTone } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { stateLabel } from '@/lib/incident-state'
import { screens } from '@/lib/precinct'
import { usingMockData } from '@/realtime/app-incident-stream'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import DecisionPanel from './DecisionPanel'
import { DECISION_REFRESH_MS, decisionRules, isDecided, isMoving, latestRun } from './decision'
import { displayPath, parseUnifiedDiff, type DiffFile } from './diff'
import DiffViewer, { ChangeCounts } from './DiffViewer'
import ValidationPanel from './ValidationPanel'

export default function RemediationPage() {
  const { remediationId = '' } = useParams()
  return <RemediationScreen key={remediationId} id={remediationId} />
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

const iconClass = 'size-4 text-shift-accent'

function RemediationScreen({ id }: { id: string }) {
  // The decision is stored first and the worker moves the fix on afterwards, so one refetch after
  // Approve is not enough: keep reading until the fix stops moving.
  const remediation = useGetRemediation(id, {
    query: {
      refetchInterval: ({ state }) => (state.data && isMoving(state.data.status) ? DECISION_REFRESH_MS : false),
    },
  })
  const refetchInterval = remediation.data && isMoving(remediation.data.status) ? DECISION_REFRESH_MS : false
  // An empty text/x-diff body decodes to undefined, which a query cannot resolve to; treat it as ''.
  const diff = useGetRemediationDiff(id, {
    query: { queryFn: async ({ signal }) => (await getRemediationDiff(id, { signal })) ?? '' },
  })
  const validation = useGetRemediationValidation(id, { query: { refetchInterval } })
  const incidentId = remediation.data?.incidentId ?? ''
  const incident = useGetIncident(incidentId, { query: { enabled: incidentId !== '', refetchInterval } })
  const attempts = useGetIncidentRemediations(incidentId, { query: { enabled: incidentId !== '', refetchInterval } })

  const files = useMemo(() => (diff.data === undefined ? undefined : parseUnifiedDiff(diff.data)), [diff.data])

  const header = (
    <PageHeader title={screens.remediation.title}>
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant="outline" className="max-w-full font-mono [overflow-wrap:anywhere]">
          <span className="sr-only">Remediation id </span>
          <span>{id}</span>
        </Badge>
        {usingMockData() ? <SimulatedTag /> : null}
      </div>
    </PageHeader>
  )

  if (remediation.error instanceof ApiError && remediation.error.isNotFound && !remediation.data) {
    return (
      <section>
        {header}
        <Card tone="none" className="p-6">
          <h2 className="text-lg font-semibold">Remediation not found</h2>
          <p className="mt-1 text-sm text-muted-foreground">There is no proposed fix with this id.</p>
          <Link to="/overview" className="mt-3 inline-block text-sm underline underline-offset-4">
            Back to overview
          </Link>
        </Card>
      </section>
    )
  }

  const rules = remediation.data
    ? decisionRules({
        remediation: remediation.data,
        incidentState: incident.data?.state,
        latestAttempt: attempts.data ? Math.max(...attempts.data.filter((r) => r.kind === 'CodePatch').map((r) => r.attempt), remediation.data.attempt) : undefined,
        validation: validation.data === undefined ? undefined : latestRun(validation.data),
      })
    : null

  return (
    <section>
      {header}
      <div className="space-y-4">
        <QueryPanel name="remediation" query={remediation}>
          {(data) => (
            <Summary
              remediation={data}
              files={files}
              incidentLabel={incident.data ? `${incident.data.key}: ${incident.data.title}` : null}
              incidentState={incident.data ? stateLabel(incident.data.state) : null}
            />
          )}
        </QueryPanel>

        <div className="grid items-start gap-4 lg:grid-cols-5">
          <Section title="Changes" icon={<FileDiff className={iconClass} aria-hidden="true" />} className="min-w-0 lg:col-span-3">
            <QueryPanel name="diff" query={diff}>
              {() => <DiffViewer files={files ?? []} />}
            </QueryPanel>
          </Section>

          <div className="min-w-0 space-y-4 lg:col-span-2">
            <Section title="Sandbox validation" icon={<FlaskConical className={iconClass} aria-hidden="true" />}>
              <QueryPanel name="sandbox results" query={validation}>
                {(data) => <ValidationPanel runs={data} />}
              </QueryPanel>
            </Section>

            <Section
              title="Decision"
              icon={<Gavel className={iconClass} aria-hidden="true" />}
              tone={remediation.data && rules && !isDecided(remediation.data.status) && rules.approveBlockers.length === 0 ? 'action' : 'neutral'}
            >
              {remediation.data && rules ? (
                <DecisionPanel remediation={remediation.data} rules={rules} />
              ) : (
                <p className="text-sm text-muted-foreground">The decision controls appear once the fix has loaded.</p>
              )}
              {incident.isError ? (
                <p role="alert" className="mt-3 text-sm">
                  Could not load the incident, so its state cannot be checked.
                </p>
              ) : null}
            </Section>
          </div>
        </div>
      </div>
    </section>
  )
}

function Summary({
  remediation,
  files,
  incidentLabel,
  incidentState,
}: {
  remediation: Remediation
  files: DiffFile[] | undefined
  incidentLabel: string | null
  incidentState: string | null
}) {
  const counts = new Map((files ?? []).map((file) => [displayPath(file), file]))
  return (
    <Section title="Proposed fix" icon={<Wrench className={iconClass} aria-hidden="true" />}>
      <div className="space-y-4">
        <dl className="grid grid-cols-2 gap-4 text-sm lg:grid-cols-4">
          {[
            ['Status', <Badge key="s" variant="outline">{remediation.status}</Badge>],
            ['Kind', remediation.kind === 'CodePatch' ? 'Code patch' : 'Rollback'],
            ['Attempt', String(remediation.attempt)],
            ['Proposed', formatDateTime(remediation.createdAt)],
          ].map(([label, value]) => (
            <div key={label as string}>
              <dt className="text-muted-foreground">{label}</dt>
              <dd className="mt-0.5">{value}</dd>
            </div>
          ))}
        </dl>
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <div className="min-w-0">
            <dt className="text-muted-foreground">Incident</dt>
            <dd className="mt-0.5 [overflow-wrap:anywhere]">
              <Link to={`/incidents/${remediation.incidentId}`} className="underline underline-offset-4">
                {incidentLabel ?? 'Open incident'}
              </Link>
              {incidentState ? <span className="text-muted-foreground"> · {incidentState}</span> : null}
            </dd>
          </div>
          <div className="min-w-0">
            <dt className="text-muted-foreground">Branch</dt>
            <dd className="mt-0.5 font-mono [overflow-wrap:anywhere]">{remediation.branchName ?? 'Not created yet'}</dd>
          </div>
        </dl>
        <div className="space-y-1 text-sm">
          <h3 className="font-medium">Explanation</h3>
          <p className="[overflow-wrap:anywhere]">{remediation.explanation}</p>
        </div>
        <div className="space-y-1 text-sm">
          <h3 className="font-medium">Risks</h3>
          <p className="[overflow-wrap:anywhere]">{remediation.risks}</p>
        </div>
        <div className="space-y-1 text-sm">
          <h3 className="font-medium">
            Files changed ({remediation.filesChanged.length}, {remediation.linesChanged} lines)
          </h3>
          <ul aria-label="Files changed" className="space-y-1">
            {remediation.filesChanged.map((path) => {
              const file = counts.get(path)
              return (
                <li key={path} className="flex flex-wrap items-center justify-between gap-2 font-mono text-xs">
                  <span className="min-w-0 [overflow-wrap:anywhere]">{path}</span>
                  {file ? <ChangeCounts additions={file.additions} deletions={file.deletions} /> : null}
                </li>
              )
            })}
          </ul>
        </div>
      </div>
    </Section>
  )
}
