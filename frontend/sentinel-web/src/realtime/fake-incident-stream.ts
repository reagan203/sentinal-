import { getIncidentTimeline } from '@/api/generated/incidents/incidents'
import { safeParseIncidentEvent, type IncidentEventEnvelope } from './events.schema'
import { IncidentSequencer } from './incident-sequencer'
import {
  overviewEventTypes,
  type IncidentEventOf,
  type IncidentEventType,
  type IncidentStream,
  type Unsubscribe,
} from './incident-stream'
import { loadReplay, type ReplayItem, type ReplayScenario } from './replay'

export interface FakeIncidentStreamOptions {
  speed?: 1 | 10
  scenario?: ReplayScenario
  startedAt?: string
  /** Sequences to deliver twice, and sequences to lose on the way to the client. */
  faults?: { duplicate?: readonly number[]; lose?: readonly number[] }
  /** Replaces the fixture replay (tests). */
  replay?: readonly ReplayItem[]
  /** Replaces the timeline API used for recovery (tests). */
  fetchTimeline?: (incidentId: string, afterSequence: number) => Promise<readonly { sequence: number }[]>
  /** Invalid events, failed recoveries and throwing handlers. Defaults to console.error. */
  onError?: (error: unknown) => void
}

type AnyHandler = (event: IncidentEventEnvelope) => void

const OVERVIEW_GROUP = 'overview'
const incidentGroup = (incidentId: string) => `incident:${incidentId}`

/** Replays fixtures/inc-1042 as if the incident hub were sending the events. */
export class FakeIncidentStream implements IncidentStream {
  readonly #replay: readonly ReplayItem[]
  readonly #speed: 1 | 10
  readonly #duplicate: ReadonlySet<number>
  readonly #lose: ReadonlySet<number>
  readonly #fetchTimeline: NonNullable<FakeIncidentStreamOptions['fetchTimeline']>
  readonly #onError: (error: unknown) => void

  readonly #handlers = new Map<IncidentEventType | 'any', Set<AnyHandler>>()
  readonly #reconnectedCallbacks = new Set<() => void>()

  // What the client wants to receive; survives an interruption.
  readonly #sequencers = new Map<string, IncidentSequencer>()
  #wantsOverview = false
  // What the hub knows about this connection; lost on an interruption.
  readonly #hubGroups = new Set<string>()

  readonly #dispatched = new Set<string>()
  #running = false
  #connected = false
  #nextIndex = 0
  #timer: ReturnType<typeof setTimeout> | undefined

  constructor(options: FakeIncidentStreamOptions = {}) {
    const scenario = options.scenario ?? 'happy'
    const replay = options.replay ?? loadReplay(scenario, options.startedAt)
    this.#replay = replay
    this.#speed = options.speed ?? 1
    this.#duplicate = new Set(options.faults?.duplicate)
    this.#lose = new Set(options.faults?.lose)
    this.#onError = options.onError ?? ((error) => console.error('[FakeIncidentStream]', error))
    this.#fetchTimeline =
      options.fetchTimeline ??
      (scenario === 'happy'
        ? (incidentId, afterSequence) => getIncidentTimeline(incidentId, { afterSequence })
        : // The mocked timeline only holds the 64 normal events, so this replay recovers from itself.
          async (incidentId, afterSequence) =>
            replay
              .map((item) => item.envelope)
              .filter((event) => event.incidentId === incidentId && event.sequence > afterSequence))
  }

  /** Groups the hub currently has for this connection. */
  get hubGroups(): readonly string[] {
    return [...this.#hubGroups]
  }

  lastSeen(incidentId: string): number {
    return this.#sequencers.get(incidentId)?.lastSeen ?? 0
  }

  async start(): Promise<void> {
    if (this.#running) return
    this.#running = true
    this.#connected = true
    this.#rejoinGroups()
    this.#scheduleNext()
  }

  async stop(): Promise<void> {
    clearTimeout(this.#timer)
    this.#running = false
    this.#connected = false
    this.#nextIndex = 0
    for (const sequencer of this.#sequencers.values()) sequencer.close()
    this.#sequencers.clear()
    this.#wantsOverview = false
    this.#hubGroups.clear()
    this.#dispatched.clear()
  }

  async joinIncident(incidentId: string): Promise<void> {
    this.#assertStarted('joinIncident')
    if (this.#sequencers.has(incidentId)) return
    const sequencer = new IncidentSequencer({
      fetchMissed: async (afterSequence) => {
        const events = await this.#fetchTimeline(incidentId, afterSequence)
        // The mocked timeline already holds the whole incident; hide what has not happened yet.
        const published = this.#publishedSequence()
        return events.filter((event) => event.sequence <= published)
      },
      apply: (event) => this.#dispatch(event),
      onError: this.#onError,
    })
    this.#sequencers.set(incidentId, sequencer)
    // During an interruption the group is joined, and the timeline read, on reconnecting.
    if (!this.#connected) return
    // Join, then read the timeline (docs/components/realtime.md); the hub sends no history.
    this.#hubGroups.add(incidentGroup(incidentId))
    await sequencer.recover()
  }

  async leaveIncident(incidentId: string): Promise<void> {
    this.#sequencers.get(incidentId)?.close()
    this.#sequencers.delete(incidentId)
    this.#hubGroups.delete(incidentGroup(incidentId))
  }

  async joinOverview(): Promise<void> {
    this.#assertStarted('joinOverview')
    this.#wantsOverview = true
    if (this.#connected) this.#hubGroups.add(OVERVIEW_GROUP)
  }

  async leaveOverview(): Promise<void> {
    this.#wantsOverview = false
    this.#hubGroups.delete(OVERVIEW_GROUP)
  }

  on<T extends IncidentEventType>(type: T, handler: (event: IncidentEventOf<T>) => void): Unsubscribe {
    // #dispatch looks handlers up by event.type, so this handler only ever receives type T.
    return this.#addHandler(type, handler as AnyHandler)
  }

  onAny(handler: AnyHandler): Unsubscribe {
    return this.#addHandler('any', handler)
  }

  onReconnected(callback: () => void): Unsubscribe {
    this.#reconnectedCallbacks.add(callback)
    return () => void this.#reconnectedCallbacks.delete(callback)
  }

  /** Drops the connection. The incident goes on: events published meanwhile are missed. */
  simulateInterruption(): void {
    this.#connected = false
    this.#hubGroups.clear()
  }

  /** Reconnects, rejoins groups, then recovers missed events from the timeline. */
  async simulateReconnect(): Promise<void> {
    if (!this.#running || this.#connected) return
    this.#connected = true
    this.#rejoinGroups()
    await Promise.all([...this.#sequencers.values()].map((sequencer) => sequencer.recover()))
    if (!this.#connected) return
    for (const callback of [...this.#reconnectedCallbacks]) this.#guard(callback)
  }

  #assertStarted(method: string): void {
    if (!this.#running) {
      throw new Error(`${method}() was called before start() completed. Await start() first.`)
    }
  }

  #rejoinGroups(): void {
    for (const incidentId of this.#sequencers.keys()) this.#hubGroups.add(incidentGroup(incidentId))
    if (this.#wantsOverview) this.#hubGroups.add(OVERVIEW_GROUP)
  }

  #publishedSequence(): number {
    return this.#nextIndex === 0 ? 0 : this.#replay[this.#nextIndex - 1].envelope.sequence
  }

  #scheduleNext(): void {
    const item = this.#replay.at(this.#nextIndex)
    if (!item) return
    const previousOffset = this.#nextIndex === 0 ? 0 : this.#replay[this.#nextIndex - 1].offsetMs
    this.#timer = setTimeout(
      () => {
        this.#nextIndex += 1
        // Scheduled first, so a handler that calls stop() also cancels the next event.
        this.#scheduleNext()
        this.#send(item)
      },
      (item.offsetMs - previousOffset) / this.#speed,
    )
  }

  #send({ envelope }: ReplayItem): void {
    if (!this.#connected || this.#lose.has(envelope.sequence)) return
    this.#receive(envelope)
    if (this.#duplicate.has(envelope.sequence)) this.#receive(envelope)
  }

  #receive(candidate: unknown): void {
    const parsed = safeParseIncidentEvent(candidate)
    if (!parsed.success) {
      this.#onError(parsed.error)
      return
    }
    const event = parsed.data
    // An event in both groups takes the incident route only.
    if (this.#hubGroups.has(incidentGroup(event.incidentId))) {
      this.#sequencers.get(event.incidentId)?.receive(event)
    } else if (this.#hubGroups.has(OVERVIEW_GROUP) && overviewEventTypes.has(event.type)) {
      // Overview sequences have gaps by design, so there is no gap recovery here.
      this.#dispatch(event)
    }
  }

  #dispatch(event: IncidentEventEnvelope): void {
    const id = `${event.incidentId}:${event.sequence}`
    if (this.#dispatched.has(id)) return
    this.#dispatched.add(id)
    const handlers = [...(this.#handlers.get(event.type) ?? []), ...(this.#handlers.get('any') ?? [])]
    for (const handler of handlers) this.#guard(() => handler(event))
  }

  #guard(callback: () => void): void {
    try {
      callback()
    } catch (error) {
      this.#onError(error)
    }
  }

  #addHandler(key: IncidentEventType | 'any', handler: AnyHandler): Unsubscribe {
    const handlers = this.#handlers.get(key) ?? new Set<AnyHandler>()
    this.#handlers.set(key, handlers)
    handlers.add(handler)
    return () => void handlers.delete(handler)
  }
}
