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
 *
 * Lifecycle: await start() before joining any group. joinIncident() and joinOverview() reject
 * when the stream has not been started, or has been stopped, and record nothing. A join made while
 * a started stream is reconnecting is kept, and completed when the connection is back.
 */
export interface IncidentStream {
  start(): Promise<void>
  /** Stops delivery and forgets groups. Handlers stay registered until they are unsubscribed. */
  stop(): Promise<void>
  /**
   * Takes the incident UUID, like the hub method; the hub does not accept INC-n keys.
   *
   * When connected, joining must, in this order:
   * 1. join the SignalR incident group (JoinIncident);
   * 2. fetch the historical timeline through REST (GET /incidents/{id}/timeline);
   * 3. dispatch those events in sequence order;
   * 4. hold live events that arrive during that fetch, then dispatch them without duplicates.
   *
   * The server sends no history when a client joins a group, only events published afterwards.
   * A real SignalR client must therefore always fetch the timeline after joining.
   */
  joinIncident(incidentId: string): Promise<void>
  leaveIncident(incidentId: string): Promise<void>
  joinOverview(): Promise<void>
  leaveOverview(): Promise<void>
  on<T extends IncidentEventType>(type: T, handler: (event: IncidentEventOf<T>) => void): Unsubscribe
  onAny(handler: (event: IncidentEventEnvelope) => void): Unsubscribe
  /**
   * Runs after a reconnect, once groups are rejoined and missed events were read from the timeline
   * (GET /incidents/{id}/timeline?afterSequence=<lastSeen>) and dispatched in order. `recovered` is
   * false when that read failed or returned unreadable events, so the client is not known to be in
   * sync. Overview users refetch here.
   */
  onReconnected(callback: (result: { recovered: boolean }) => void): Unsubscribe
  /**
   * The transport's state. `disconnected` when the connection drops or the stream stops;
   * `reconnecting` while it is coming back (groups not yet rejoined, gap not yet filled);
   * `connected` only after a reconnect has finished, just before onReconnected runs.
   */
  onConnectionChange(callback: (state: ConnectionState) => void): Unsubscribe
}

export type ConnectionState = 'connected' | 'reconnecting' | 'disconnected'

/** The only events the hub sends to the `overview` group. */
export const overviewEventTypes: ReadonlySet<IncidentEventType> = new Set<IncidentEventType>([
  'IncidentDetected',
  'IncidentStateChanged',
  'IncidentEscalated',
  'IncidentResolved',
])
