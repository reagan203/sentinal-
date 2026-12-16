import { Fingerprint, Gavel, Lock, ScrollText } from 'lucide-react'
import { cn } from '@/lib/utils'
import { screens } from '@/lib/precinct'
import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { ApiError } from '@/api/http'
import {
  useGetIncident,
  useGetIncidentEvidence,
  useGetIncidentFindings,
  useGetIncidentRemediations,
} from '@/api/generated/incidents/incidents'
import type { IncidentDetail, IncidentState } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { latestRemediation } from '../remediation/latest'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { isActive, stateLabel, stateTone } from '@/lib/incident-state'
import { usingMockData, type CreateStream } from '@/realtime/app-incident-stream'
import { LiveIndicator, SimulatedTag } from '@/components/LiveStatus'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import EscalationBanner from './EscalationBanner'
import { evidenceElementId } from './evidence'
import EvidencePanel from './EvidencePanel'
import FindingsPanel from './FindingsPanel'
import IncidentActions from './IncidentActions'
import { needsHuman, replayStatus } from './timeline'
import TimelinePanel from './TimelinePanel'
import { useIncidentTimeline } from './use-incident-timeline'

interface InvestigationPageProps {
  /** Replaces the incident stream (tests). Must be a stable function. */
  createStream?: CreateStream
}

export default function InvestigationPage({ createStream }: InvestigationPageProps) {
  const { incidentId = '' } = useParams()
  // The key gives every incident its own timeline, stream and selection.
  return <Investigation key={incidentId} idOrKey={incidentId} createStream={createStream} />
}

function Investigation({ idOrKey, createStream }: { idOrKey: string; createStream?: CreateStream }) {
  const incident = useGetIncident(idOrKey)
  const evidence = useGetIncidentEvidence(idOrKey)
  const findings = useGetIncidentFindings(idOrKey)
  // Refetched by useIncidentTimeline when the stream announces a new fix.
  const remediations = useGetIncidentRemediations(idOrKey)
  const { events, unreadable, status, polled } = useIncidentTimeline(idOrKey, incident.data?.id, createStream)
  const [selectedId, setSelectedId] = useState<string | null>(null)

  const replayed = replayStatus(events)
  const state = replayed.state ?? incident.data?.state
  const escalation =
    replayed.escalation ??
    (state && needsHuman(state) ? { state, reason: null, lastState: null, occurredAt: null } : null)

  // MSW serves the finished incident. In the replay, only show what its events have announced so far.
  const announced = usingMockData()
    ? new Set(
        events.flatMap((event) => {
          if (event.type === 'EvidenceCollected') return [event.payload.evidenceId]
          return event.type === 'FindingCreated' ? [event.payload.findingId] : []
        }),
      )
    : null
  const visible = <T extends { id: string }>(items: T[]) =>
    announced ? items.filter((item) => announced.has(item.id)) : items
  // Likewise the replay only links to the fix once it has announced one.
  const fixAnnounced = !usingMockData() || events.some((event) => event.type === 'RemediationGenerated')
  const fix = fixAnnounced ? latestRemediation(remediations.data ?? []) : undefined

  const toggleEvidence = (id: string) => setSelectedId((current) => (current === id ? null : id))
  function showEvidence(id: string) {
    setSelectedId(id)
    // Focusing also scrolls to the item, which can be far away on a phone.
    document.getElementById(evidenceElementId(id))?.focus()
  }

  if (incident.error instanceof ApiError && incident.error.isNotFound && !incident.data) {
    return (
      <section>
        <PageHeader title="Incident not found" description={`There is no incident ${idOrKey}.`}>
          <Link to="/overview" className="text-sm underline underline-offset-4">
            Back to overview
          </Link>
        </PageHeader>
      </section>
    )
  }

  return (
    <section>
      <PageHeader
        title={screens.investigation.title}
      >
        <div className="flex items-center gap-2">
          {incident.data ? <LiveIndicator status={status} /> : null}
          {usingMockData() ? <SimulatedTag /> : null}
        </div>
        {fix ? (
          <Button asChild size="sm" className="ml-auto">
            <Link to={`/remediations/${fix.id}`}>
              <Gavel className="size-4" aria-hidden="true" />
              View proposed fix
            </Link>
          </Button>
        ) : null}
      </PageHeader>
      <div className="space-y-4">
        {escalation ? <EscalationBanner escalation={escalation} /> : null}
        <QueryPanel name="incident" query={incident}>
          {(data) => <IncidentHeading incident={data} state={state ?? data.state} />}
        </QueryPanel>
        {/* The replay is a recording, so there is nothing to act on. */}
        {incident.data && !usingMockData() ? (
          <IncidentActions incidentId={incident.data.id} state={state ?? incident.data.state} />
        ) : null}
        {incident.data ? (
          <div className="grid items-start gap-4 lg:grid-cols-5">
            {/* Left: the live log and the evidence it collects. Right: what the evidence points to. */}
            <div className="min-w-0 space-y-4 lg:col-span-2">
              <Card tone="agent" className="min-w-0">
                <CardHeader>
                  <CardTitle className="flex items-center gap-2"><ScrollText className="size-4 text-shift-accent" aria-hidden="true" />Case log</CardTitle>
                </CardHeader>
                <CardContent>
                  {status === 'unavailable' ? (
                    <QueryPanel name="timeline" query={polled}>
                      {() => <TimelinePanel events={events} />}
                    </QueryPanel>
                  ) : (
                    <TimelinePanel events={events} />
                  )}
                  {unreadable > 0 ? (
                    <p role="alert" className="mt-3 text-sm">
                      {unreadable} timeline {unreadable === 1 ? 'event' : 'events'} could not be read.
                    </p>
                  ) : null}
                </CardContent>
              </Card>
              <Card tone="agent">
                <CardHeader>
                  <CardTitle className="flex items-center gap-2"><Lock className="size-4 text-shift-accent" aria-hidden="true" />Evidence locker</CardTitle>
                </CardHeader>
                <CardContent>
                  <QueryPanel name="evidence" query={evidence}>
                    {(data) => (
                      <EvidencePanel evidence={visible(data)} selectedId={selectedId} onSelect={toggleEvidence} />
                    )}
                  </QueryPanel>
                </CardContent>
              </Card>
            </div>
            <div className="min-w-0 lg:col-span-3">
              <Card tone="agent">
                <CardHeader>
                  <CardTitle className="flex items-center gap-2"><Fingerprint className="size-4 text-shift-accent" aria-hidden="true" />Suspect lineup</CardTitle>
                </CardHeader>
                <CardContent>
                  <QueryPanel name="findings" query={findings}>
                    {(data) => (
                      <FindingsPanel
                        findings={visible(data)}
                        evidence={visible(evidence.data ?? [])}
                        selectedEvidenceId={selectedId}
                        onSelectEvidence={showEvidence}
                      />
                    )}
                  </QueryPanel>
                </CardContent>
              </Card>
            </div>
          </div>
        ) : null}
      </div>
    </section>
  )
}

function IncidentHeading({ incident, state }: { incident: IncidentDetail; state: IncidentState }) {
  const sirenOn = isActive(state) && incident.severity === 'Critical'
  return (
    // The siren already marks an active critical case; it replaces the hover glow there.
    <Card
      tone={sirenOn ? 'none' : isActive(state) ? 'degraded' : 'neutral'}
      className={cn('p-6', sirenOn && 'siren')}
    >
      <div className="flex flex-wrap items-start justify-between gap-3">
        <h2 className="min-w-0 text-lg font-semibold [overflow-wrap:anywhere]">
          {incident.key}: {incident.title}
        </h2>
        <Badge variant={stateTone(state)}>{stateLabel(state)}</Badge>
      </div>
      <dl className="mt-4 grid grid-cols-2 gap-4 text-sm lg:grid-cols-4">
        {[
          ['Service', incident.serviceName],
          ['Severity', incident.severity],
          ['Started', formatDateTime(incident.startedAt)],
          ['Resolved', !isActive(state) && incident.resolvedAt ? formatDateTime(incident.resolvedAt) : 'Not resolved'],
        ].map(([label, value]) => (
          <div key={label}>
            <dt className="text-muted-foreground">{label}</dt>
            <dd className="mt-0.5">{value}</dd>
          </div>
        ))}
      </dl>
    </Card>
  )
}
