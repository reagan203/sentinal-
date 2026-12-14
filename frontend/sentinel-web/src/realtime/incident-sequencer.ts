import { safeParseIncidentEvent, type IncidentEventEnvelope } from './events.schema'

export interface IncidentSequencerOptions {
  /** Reads persisted events with a sequence greater than `afterSequence`. */
  fetchMissed: (afterSequence: number) => Promise<readonly unknown[]>
  apply: (event: IncidentEventEnvelope) => void
  onError: (error: unknown) => void
}

/**
 * Orders the events of one incident: drops duplicates and fills gaps from the timeline, which is
 * the source of truth. Transport-independent, so the real SignalR stream can reuse it.
 */
export class IncidentSequencer {
  readonly #options: IncidentSequencerOptions
  readonly #buffer = new Map<number, IncidentEventEnvelope>()
  #lastSeen = 0
  #recovery: Promise<void> | null = null
  #closed = false

  constructor(options: IncidentSequencerOptions) {
    this.#options = options
  }

  get lastSeen(): number {
    return this.#lastSeen
  }

  /** Handles a live event. Events that arrive during a recovery wait for it to finish. */
  receive(event: IncidentEventEnvelope): void {
    if (this.#closed || event.sequence <= this.#lastSeen) return
    this.#buffer.set(event.sequence, event)
    if (this.#recovery) return
    this.#drain()
    if (this.#buffer.size > 0) void this.#startRecovery()
  }

  /** Reads the timeline now, after any recovery already running (its snapshot may be too old). */
  async recover(): Promise<void> {
    while (this.#recovery) await this.#recovery
    if (!this.#closed) await this.#startRecovery()
  }

  close(): void {
    this.#closed = true
    this.#buffer.clear()
  }

  #startRecovery(): Promise<void> {
    this.#recovery = this.#runRecovery()
    return this.#recovery
  }

  async #runRecovery(): Promise<void> {
    try {
      do {
        const waitingBeforeFetch = new Set(this.#buffer.keys())
        const missed = await this.#options.fetchMissed(this.#lastSeen)
        if (this.#closed) return

        for (const candidate of missed) {
          const parsed = safeParseIncidentEvent(candidate)
          if (!parsed.success) this.#options.onError(parsed.error)
          else if (parsed.data.sequence > this.#lastSeen) this.#buffer.set(parsed.data.sequence, parsed.data)
        }
        this.#drain()

        // This event was already waiting when the timeline was read, so the timeline has no valid
        // event for the gap before it. Report that and move on instead of stalling forever.
        const next = Math.min(...this.#buffer.keys())
        if (waitingBeforeFetch.has(next)) {
          this.#options.onError(new Error(`Timeline has no valid event between ${this.#lastSeen} and ${next}`))
          this.#lastSeen = next - 1
          this.#drain()
        }
      } while (this.#buffer.size > 0 && !this.#closed)
    } catch (error) {
      // Buffered events are kept; the next live event or reconnect tries again.
      if (!this.#closed) this.#options.onError(error)
    } finally {
      this.#recovery = null
    }
  }

  /** Applies buffered events for as long as they are contiguous. */
  #drain(): void {
    let event = this.#buffer.get(this.#lastSeen + 1)
    while (event && !this.#closed) {
      this.#buffer.delete(event.sequence)
      this.#lastSeen = event.sequence
      this.#options.apply(event)
      event = this.#buffer.get(this.#lastSeen + 1)
    }
  }
}
