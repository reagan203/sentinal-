import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { ApiError } from '@/api/http'
import {
  useGetIncident,
  useGetIncidentEvidence,
  useGetIncidentFindings,
} from '@/api/generated/incidents/incidents'
import type { IncidentDetail, IncidentState } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { formatDateTime } from '@/lib/format'
import { isActive, stateLabel, stateTone } from '@/lib/incident-state'
import { FALLBACK_REFRESH_MS, usingMockData, type CreateStream, type LiveStatus } from '@/realtime/app-incident-stream'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import EscalationBanner from './EscalationBanner'
import { evidenceElementId } from './evidence'
import EvidencePanel from './EvidencePanel'
import FindingsPanel from './FindingsPanel'
import { needsHuman, replayStatus } from './timeline'
import TimelinePanel from './TimelinePanel'
import { useIncidentTimeline } from './use-incident-timeline'

const liveLabels: Record<LiveStatus, string> = {
  connecting: 'Connecting to live updates…',
  live: 'Live updates on',
  unavailable: `Live updates unavailable, refreshing every ${FALLBACK_REFRESH_MS / 1000} s`,
}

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
        title="Investigation"
        description="Live incident timeline, collected evidence and ranked root-cause hypotheses."
      >
        <div className="flex flex-wrap gap-2">
          {incident.data ? <Badge variant="outline">{liveLabels[status]}</Badge> : null}
          {usingMockData() ? <Badge variant="secondary">Mock data: INC-1042 replay</Badge> : null}
        </div>
      </PageHeader>
      <div className="space-y-4">
        {escalation ? <EscalationBanner escalation={escalation} /> : null}
        <QueryPanel name="incident" query={incident}>
          {(data) => <IncidentHeading incident={data} state={state ?? data.state} />}
        </QueryPanel>
        {incident.data ? (
          <div className="grid items-start gap-4 lg:grid-cols-5">
            <Card className="min-w-0 lg:col-span-2">
              <CardHeader>
                <CardTitle>Timeline</CardTitle>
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
            <div className="min-w-0 space-y-4 lg:col-span-3">
              <Card>
                <CardHeader>
                  <CardTitle>Findings</CardTitle>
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
              <Card>
                <CardHeader>
                  <CardTitle>Evidence</CardTitle>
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
          </div>
        ) : null}
      </div>
    </section>
  )
}

function IncidentHeading({ incident, state }: { incident: IncidentDetail; state: IncidentState }) {
  return (
    <Card className="p-6">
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
