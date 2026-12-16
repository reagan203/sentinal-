import { getIncidentTimeline } from '@/api/generated/incidents/incidents'
import { safeParseIncidentEvent, type IncidentEventEnvelope } from './events.schema'
import { IncidentSequencer } from './incident-sequencer'
import {
  overviewEventTypes,
  type ConnectionState,
  type IncidentEventOf,
  type IncidentEventType,
  type IncidentStream,
  type Unsubscribe,
} from './incident-stream'
import { redactTokens } from './redact-tokens'

/**
 * Names from src/Sentinel.Api/Hubs/IncidentHub.cs (the hub code is the source of truth; see
 * docs/components/realtime.md). The server sends every event twice, as a method named after the
 * event type and as the generic IncidentEvent; this client listens to the generic one only, so no
 * event is handled twice.
 */
export const HUB = {
  path: '/hubs/incidents',
  joinIncident: 'JoinIncident',
  leaveIncident: 'LeaveIncident',
  joinOverview: 'JoinOverview',
  leaveOverview: 'LeaveOverview',
  eventMethod: 'IncidentEvent',
} as const

/**
 * Waits between attempts, for a dropped connection (SignalR's automatic reconnect) and for a first
 * connection that failed (this stream). After the last one the stream gives up and screens poll.
 */
const RECONNECT_DELAYS_MS: readonly number[] = [0, 2_000, 5_000, 10_000, 20_000, 30_000]

/** The part of @microsoft/signalr's HubConnection this stream uses, so tests can drive a double. */
export interface HubConnectionLike {
  start(): Promise<void>
  stop(): Promise<void>
  invoke(method: string, ...args: unknown[]): Promise<unknown>
  on(method: string, handler: (...args: unknown[]) => void): void
  onreconnecting(callback: (error?: Error) => void): void
  onreconnected(callback: (connectionId?: string) => void): void
  onclose(callback: (error?: Error) => void): void
}

type TokenFactory = () => string | null | undefined | Promise<string | null | undefined>

export interface SignalRIncidentStreamOptions {
  /** Absolute or same-origin URL of /hubs/incidents. */
  hubUrl: string
  /**
   * The JWT. SignalR sends it as a Bearer header on negotiate and as the access_token query
   * parameter on the WebSocket, which is what the hub reads (Sentinel.Api AuthSetup, PL-06).
   */
  accessTokenFactory: TokenFactory
  /** Replaces the timeline API used to read history and fill gaps (tests). */
  fetchTimeline?: (incidentId: string, afterSequence: number) => Promise<readonly unknown[]>
  /** Dropped events, failed calls and throwing handlers. Never given a payload or a token. */
  onError?: (error: Error) => void
  reconnectDelaysMs?: readonly number[]
  /** Replaces the real HubConnection (tests). */
  createConnection?: (hubUrl: string, accessTokenFactory: () => Promise<string>) => HubConnectionLike
}

type AnyHandler = (event: IncidentEventEnvelope) => void

function safeError(error: unknown): Error {
  const message = error instanceof Error ? error.message : String(error)
  return new Error(redactTokens(message))
}

/** Enough of an invalid event to find it in the server's log, without its payload. */
const MAX_LOGGED_TYPE_LENGTH = 64
const MAX_LOGGED_PATHS = 5

/** Describes an envelope that failed validation without repeating its payload. */
function describeInvalid(candidate: unknown, issues: readonly { path: PropertyKey[] }[]): string {
  const record = typeof candidate === 'object' && candidate !== null ? (candidate as Record<string, unknown>) : {}
  const type = typeof record.type === 'string' ? record.type.slice(0, MAX_LOGGED_TYPE_LENGTH) : 'unknown'
  const sequence = typeof record.sequence === 'number' ? record.sequence : 'unknown'
  const paths = [...new Set(issues.map((issue) => issue.path.map(String).join('.') || '(root)'))].slice(0, MAX_LOGGED_PATHS)
  return `Dropped an invalid incident event (type ${type}, sequence ${sequence}); invalid at ${paths.join(', ')}`
}

/**
 * IncidentStream over the real incident hub (docs/components/realtime.md, deep-end R1).
 *
 * Reconnect order: SignalR reconnects by itself (with backoff); then the groups are rejoined, the
 * timeline is read after the last sequence seen, the missed events are applied in order without
 * duplicates, and only then is `connected` reported and onReconnected run. When the automatic
 * reconnect gives up, `disconnected` is reported and the screens fall back to polling.
 */
export class SignalRIncidentStream implements IncidentStream {
  readonly #options: SignalRIncidentStreamOptions
  readonly #fetchTimeline: NonNullable<SignalRIncidentStreamOptions['fetchTimeline']>
  readonly #onError: (error: Error) => void
  readonly #delays: readonly number[]

  readonly #handlers = new Map<IncidentEventType | 'any', Set<AnyHandler>>()
  readonly #reconnectedCallbacks = new Set<(result: { recovered: boolean }) => void>()
  readonly #connectionCallbacks = new Set<(state: ConnectionState) => void>()

  readonly #sequencers = new Map<string, IncidentSequencer>()
  #wantsOverview = false
  readonly #dispatched = new Set<string>()

  #connection: HubConnectionLike | undefined
  #running = false
  #connected = false
  #errors = 0
  #retryTimer: ReturnType<typeof setTimeout> | undefined
  // Bumped by every connection change, so an overtaken reconnect stays quiet.
  #epoch = 0

  constructor(options: SignalRIncidentStreamOptions) {
    this.#options = options
    this.#delays = options.reconnectDelaysMs ?? RECONNECT_DELAYS_MS
    this.#onError = options.onError ?? ((error) => console.warn('[SignalRIncidentStream]', error.message))
    this.#fetchTimeline =
      options.fetchTimeline ?? ((incidentId, afterSequence) => getIncidentTimeline(incidentId, { afterSequence }))
  }

  lastSeen(incidentId: string): number {
    return this.#sequencers.get(incidentId)?.lastSeen ?? 0
  }

  async start(): Promise<void> {
    if (this.#running) return
    this.#running = true
    const tokenFactory = async () => (await this.#options.accessTokenFactory()) ?? ''
    const { hubUrl, createConnection } = this.#options
    const connection = createConnection
      ? createConnection(hubUrl, tokenFactory)
      : await this.#loadConnection(hubUrl, tokenFactory)
    // Stopped while the SignalR client was downloading.
    if (!connection) return
    this.#connection = connection
    const current = () => this.#connection === connection

    connection.on(HUB.eventMethod, (candidate) => {
      if (current()) this.#receive(candidate)
    })
    connection.onreconnecting(() => {
      if (!current()) return
      this.#epoch += 1
      this.#connected = false
      this.#emitConnection('reconnecting')
    })
    connection.onreconnected(() => {
      if (current()) void this.#afterReconnect()
    })
    connection.onclose(() => {
      if (!current()) return
      // Automatic reconnect gave up: this stream is finished and the screens poll instead.
      this.#shutDown()
      this.#emitConnection('disconnected')
    })

    await this.#connectFirst(connection, 0)
  }

  /** Downloads the SignalR client. Undefined when the stream was stopped meanwhile; throws when it cannot be loaded. */
  async #loadConnection(hubUrl: string, tokenFactory: () => Promise<string>): Promise<HubConnectionLike | undefined> {
    const epoch = this.#epoch
    try {
      const { createHubConnection } = await import('./signalr-connection')
      if (epoch !== this.#epoch) return undefined
      return createHubConnection(hubUrl, tokenFactory, this.#delays)
    } catch (error) {
      if (epoch !== this.#epoch) return undefined
      this.#shutDown()
      throw safeError(error)
    }
  }

  /**
   * A failed first connection is retried with the same backoff as a dropped one, showing
   * 'reconnecting' meanwhile; joins made meanwhile are applied once it connects. start() resolves
   * after the first attempt either way, so callers can join at once.
   */
  async #connectFirst(connection: HubConnectionLike, attempt: number): Promise<void> {
    try {
      await connection.start()
    } catch (error) {
      if (this.#connection !== connection) return
      this.#onError(safeError(error))
      if (attempt === 0) this.#emitConnection('reconnecting')
      if (attempt >= this.#delays.length) {
        this.#shutDown()
        this.#emitConnection('disconnected')
        return
      }
      this.#retryTimer = setTimeout(() => {
        this.#retryTimer = undefined
        void this.#connectFirst(connection, attempt + 1)
      }, this.#delays[attempt])
      return
    }
    if (this.#connection !== connection) return
    if (attempt === 0) this.#connected = true
    // Connected after retrying: join what was asked for meanwhile, then report as a reconnect.
    else await this.#afterReconnect()
  }

  async stop(): Promise<void> {
    const connection = this.#connection
    const wasRunning = this.#running
    this.#shutDown()
    await connection?.stop().catch(() => undefined)
    if (wasRunning) this.#emitConnection('disconnected')
  }

  async joinIncident(incidentId: string): Promise<void> {
    this.#assertStarted('joinIncident')
    if (this.#sequencers.has(incidentId)) return
    const sequencer = new IncidentSequencer({
      fetchMissed: (afterSequence) => this.#fetchTimeline(incidentId, afterSequence),
      apply: (event) => this.#dispatch(event),
      onError: (error) => this.#fail(error),
    })
    this.#sequencers.set(incidentId, sequencer)
    // While reconnecting the group is joined, and the timeline read, once the connection is back.
    if (!this.#connected) return
    try {
      // Join, then read the timeline: the hub sends no history, so this order misses nothing.
      await this.#connection?.invoke(HUB.joinIncident, incidentId)
    } catch (error) {
      sequencer.close()
      if (this.#sequencers.get(incidentId) === sequencer) this.#sequencers.delete(incidentId)
      throw safeError(error)
    }
    await sequencer.recover()
  }

  async leaveIncident(incidentId: string): Promise<void> {
    const sequencer = this.#sequencers.get(incidentId)
    if (!sequencer) return
    sequencer.close()
    this.#sequencers.delete(incidentId)
    if (this.#connected) await this.#invokeQuietly(HUB.leaveIncident, incidentId)
  }

  async joinOverview(): Promise<void> {
    this.#assertStarted('joinOverview')
    if (this.#wantsOverview) return
    this.#wantsOverview = true
    if (!this.#connected) return
    try {
      await this.#connection?.invoke(HUB.joinOverview)
    } catch (error) {
      this.#wantsOverview = false
      throw safeError(error)
    }
  }

  async leaveOverview(): Promise<void> {
    if (!this.#wantsOverview) return
    this.#wantsOverview = false
    if (this.#connected) await this.#invokeQuietly(HUB.leaveOverview)
  }

  on<T extends IncidentEventType>(type: T, handler: (event: IncidentEventOf<T>) => void): Unsubscribe {
    // #dispatch looks handlers up by event.type, so this handler only ever receives type T.
    return this.#addHandler(type, handler as AnyHandler)
  }

  onAny(handler: AnyHandler): Unsubscribe {
    return this.#addHandler('any', handler)
  }

  onReconnected(callback: (result: { recovered: boolean }) => void): Unsubscribe {
    this.#reconnectedCallbacks.add(callback)
    return () => void this.#reconnectedCallbacks.delete(callback)
  }

  onConnectionChange(callback: (state: ConnectionState) => void): Unsubscribe {
    this.#connectionCallbacks.add(callback)
    return () => void this.#connectionCallbacks.delete(callback)
  }

  /** UI-11 order: rejoin the groups, read after lastSeen, apply, then report connected. */
  async #afterReconnect(): Promise<void> {
    const epoch = (this.#epoch += 1)
    this.#connected = true
    const errorsBefore = this.#errors
    const joins = [...this.#sequencers.keys()].map((id) => this.#connection?.invoke(HUB.joinIncident, id))
    if (this.#wantsOverview) joins.push(this.#connection?.invoke(HUB.joinOverview))
    const results = await Promise.allSettled(joins)
    for (const result of results) if (result.status === 'rejected') this.#fail(result.reason)
    if (epoch !== this.#epoch) return
    await Promise.all([...this.#sequencers.values()].map((sequencer) => sequencer.recover()))
    if (epoch !== this.#epoch || !this.#connected) return
    const recovered = this.#errors === errorsBefore
    this.#emitConnection('connected')
    for (const callback of [...this.#reconnectedCallbacks]) this.#guard(() => callback({ recovered }))
  }

  #shutDown(): void {
    clearTimeout(this.#retryTimer)
    this.#retryTimer = undefined
    this.#epoch += 1
    this.#running = false
    this.#connected = false
    this.#connection = undefined
    for (const sequencer of this.#sequencers.values()) sequencer.close()
    this.#sequencers.clear()
    this.#wantsOverview = false
    this.#dispatched.clear()
  }

  async #invokeQuietly(method: string, ...args: unknown[]): Promise<void> {
    try {
      await this.#connection?.invoke(method, ...args)
    } catch (error) {
      // Leaving is best effort: the server forgets the groups when the connection ends.
      this.#fail(error)
    }
  }

  #receive(candidate: unknown): void {
    const parsed = safeParseIncidentEvent(candidate)
    if (!parsed.success) {
      this.#fail(new Error(describeInvalid(candidate, parsed.error.issues)))
      return
    }
    const event = parsed.data
    // The incident group and the overview group may both deliver an event; dispatch dedups.
    const sequencer = this.#sequencers.get(event.incidentId)
    if (sequencer) sequencer.receive(event)
    else if (this.#wantsOverview && overviewEventTypes.has(event.type)) this.#dispatch(event)
  }

  #dispatch(event: IncidentEventEnvelope): void {
    const id = `${event.incidentId}:${event.sequence}`
    if (this.#dispatched.has(id)) return
    this.#dispatched.add(id)
    const handlers = [...(this.#handlers.get(event.type) ?? []), ...(this.#handlers.get('any') ?? [])]
    for (const handler of handlers) this.#guard(() => handler(event))
  }

  #emitConnection(state: ConnectionState): void {
    for (const callback of [...this.#connectionCallbacks]) this.#guard(() => callback(state))
  }

  #fail(error: unknown): void {
    this.#errors += 1
    this.#onError(safeError(error))
  }

  #guard(callback: () => void): void {
    try {
      callback()
    } catch (error) {
      this.#onError(safeError(error))
    }
  }

  #assertStarted(method: string): void {
    if (!this.#running) throw new Error(`${method}() was called before start() completed. Await start() first.`)
  }

  #addHandler(key: IncidentEventType | 'any', handler: AnyHandler): Unsubscribe {
    const handlers = this.#handlers.get(key) ?? new Set<AnyHandler>()
    this.#handlers.set(key, handlers)
    handlers.add(handler)
    return () => void handlers.delete(handler)
  }
}
