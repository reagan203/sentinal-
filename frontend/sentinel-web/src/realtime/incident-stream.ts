import type { IncidentEventEnvelope } from './events.schema'

export type IncidentEventType = IncidentEventEnvelope['type']
export type IncidentEventOf<T extends IncidentEventType> = Extract<IncidentEventEnvelope, { type: T }>
export type Unsubscribe = () => void

/**
 * Client side of the incident hub (docs/components/realtime.md), independent of the transport.
 *
 * The stream owns deduplication, gap recovery and rejoining groups after a reconnect. Each event
 * is dispatched at most once between start() and stop(). Use either on() or onAny() in a given
 * component: an event reaches both kinds of handler.
 */
export interface IncidentStream {
  start(): Promise<void>
  /** Stops delivery and forgets groups. Handlers stay registered until they are unsubscribed. */
  stop(): Promise<void>
  /** Takes the incident UUID, like the hub method; the hub does not accept INC-n keys. */
  joinIncident(incidentId: string): Promise<void>
  leaveIncident(incidentId: string): Promise<void>
  joinOverview(): Promise<void>
  leaveOverview(): Promise<void>
  on<T extends IncidentEventType>(type: T, handler: (event: IncidentEventOf<T>) => void): Unsubscribe
  onAny(handler: (event: IncidentEventEnvelope) => void): Unsubscribe
  /** Runs after groups are rejoined and recovery was attempted. Overview users refetch here. */
  onReconnected(callback: () => void): Unsubscribe
}

/** The only events the hub sends to the `overview` group. */
export const overviewEventTypes: ReadonlySet<IncidentEventType> = new Set<IncidentEventType>([
  'IncidentDetected',
  'IncidentStateChanged',
  'IncidentEscalated',
  'IncidentResolved',
])
