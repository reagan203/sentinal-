// One behavioural suite for every IncidentStream: the fake replay (mock mode) and the SignalR client
// (UI-17). Each harness plays the server: it publishes events, drops and restores the connection,
// and answers the timeline API with what has been published so far.
import { buildTimeline, IDS } from '@/mocks/fixtures'
import { hubConnectionDouble } from '@/test/hub-connection-double'
import type { ConnectionState, IncidentStream } from './incident-stream'
import { FakeIncidentStream } from './fake-incident-stream'
import { loadReplay } from './replay'
import { SignalRIncidentStream } from './signalr-incident-stream'
import type { IncidentEventEnvelope } from './events.schema'

const INCIDENT = IDS.incident
const range = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => from + i)
const MARKER = 'PAYLOAD-MARKER-must-not-be-logged'

type FetchTimeline = (incidentId: string, afterSequence: number) => Promise<readonly unknown[]>

interface HarnessOptions {
  /** The server's timeline read. The harness only ever returns events already published. */
  fetchTimeline?: FetchTimeline
  /** Replaces the envelope with this sequence before it is sent live (not in the timeline). */
  corrupt?: { sequence: number; envelope: unknown }
  duplicate?: readonly number[]
}

interface Harness {
  stream: IncidentStream & { lastSeen(incidentId: string): number }
  errors: Error[]
  /** The server publishes every event up to this sequence; connected clients receive them live. */
  publishUntil(sequence: number): Promise<void>
  drop(): void
  /** Starts the reconnect. Await settle() for it to finish. */
  restore(): void
  settle(): Promise<void>
  /** The hub's groups for this connection. */
  groups(): string[]
  published(): number
}

const events = buildTimeline()

function timelineAfter(after: number, published: number) {
  return events.filter((event) => event.sequence > after && event.sequence <= published)
}

const settle = async () => {
  for (let i = 0; i < 10; i += 1) await vi.advanceTimersByTimeAsync(0)
}

const harnesses: Record<string, (options: HarnessOptions) => Harness> = {
  fake(options) {
    const errors: Error[] = []
    const replay = loadReplay('happy').map((item) =>
      options.corrupt && item.envelope.sequence === options.corrupt.sequence
        ? { ...item, envelope: options.corrupt.envelope as IncidentEventEnvelope }
        : item,
    )
    let now = 0
    let published = 0
    const stream = new FakeIncidentStream({
      replay,
      faults: { duplicate: options.duplicate },
      // The fake hides events that have not been replayed yet.
      // The harness reads only valid fixture envelopes, which all carry a sequence.
      fetchTimeline: (options.fetchTimeline ?? (async (_id, after) => timelineAfter(after, 64))) as (
        id: string,
        after: number,
      ) => Promise<readonly { sequence: number }[]>,
      onError: (error) => errors.push(error instanceof Error ? error : new Error(String(error))),
    })
    return {
      stream,
      errors,
      async publishUntil(sequence) {
        const due = replay[sequence - 1].offsetMs
        await vi.advanceTimersByTimeAsync(due - now)
        now = due
        published = sequence
        await settle()
      },
      drop: () => stream.simulateInterruption(),
      restore: () => void stream.simulateReconnect(),
      settle,
      groups: () => [...stream.hubGroups].sort(),
      published: () => published,
    }
  },

  signalr(options) {
    const errors: Error[] = []
    const hub = hubConnectionDouble()
    let published = 0
    const stream = new SignalRIncidentStream({
      hubUrl: 'http://localhost:8080/hubs/incidents',
      accessTokenFactory: () => 'test-token',
      createConnection: hub.create,
      fetchTimeline: options.fetchTimeline
        ? (id, after) => options.fetchTimeline!(id, after).then((list) => list.filter((e) => (e as IncidentEventEnvelope).sequence <= published))
        : async (_id, after) => timelineAfter(after, published),
      onError: (error) => errors.push(error),
    })
    return {
      stream,
      errors,
      async publishUntil(sequence) {
        while (published < sequence) {
          published += 1
          const live = options.corrupt?.sequence === published ? options.corrupt.envelope : events[published - 1]
          const times = options.duplicate?.includes(published) ? 2 : 1
          for (let i = 0; i < times; i += 1) hub.send(`incident:${INCIDENT}`, live)
        }
        await settle()
      },
      drop: () => hub.drop(),
      restore: () => hub.restore(),
      settle,
      groups: hub.groups,
      published: () => published,
    }
  },
}

/** A timeline whose reads after the join the test answers by hand, to hold a gap fill in flight. */
function heldTimeline() {
  const calls: { after: number; resolve: () => void }[] = []
  let joined = false
  const fetchTimeline: FetchTimeline = async (_id, after) => {
    if (!joined) {
      joined = true
      return timelineAfter(after, 64)
    }
    return new Promise((resolve) => calls.push({ after, resolve: () => resolve(timelineAfter(after, 64)) }))
  }
  return { calls, fetchTimeline }
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
})

afterEach(() => {
  vi.useRealTimers()
})

describe.each(Object.keys(harnesses))('IncidentStream behaviour: %s', (name) => {
  let h: Harness
  let received: IncidentEventEnvelope[]
  let typed: number[]
  let states: ConnectionState[]
  let reconnects: { recovered: boolean; lastSeen: number }[]
  const sequences = () => received.map((event) => event.sequence)

  async function connect(options: HarnessOptions = {}, upTo = 0) {
    h = harnesses[name](options)
    received = []
    typed = []
    states = []
    reconnects = []
    h.stream.onAny((event) => received.push(event))
    h.stream.on('EvidenceCollected', (event) => typed.push(event.sequence))
    h.stream.onConnectionChange((state) => states.push(state))
    h.stream.onReconnected(({ recovered }) => reconnects.push({ recovered, lastSeen: h.stream.lastSeen(INCIDENT) }))
    await h.stream.start()
    await h.stream.joinIncident(INCIDENT)
    if (upTo > 0) await h.publishUntil(upTo)
  }

  afterEach(async () => {
    await h.stream.stop()
  })

  it('delivers live events in order, to onAny and to typed handlers', async () => {
    await connect({}, 20)
    expect(sequences()).toEqual(range(1, 20))
    expect(typed).toEqual(events.filter((e) => e.sequence <= 20 && e.type === 'EvidenceCollected').map((e) => e.sequence))
    expect(h.groups()).toEqual([`incident:${INCIDENT}`])
  })

  it('drops an invalid envelope, reports it without its payload, and recovers the event from the timeline', async () => {
    const bad = { ...events[4], payload: { evidenceId: 42, note: MARKER } }
    await connect({ corrupt: { sequence: 5, envelope: bad } }, 8)
    // The timeline holds the valid event 5, so nothing is lost.
    expect(sequences()).toEqual(range(1, 8))
    expect(h.errors.length).toBeGreaterThan(0)
    if (name === 'signalr') {
      expect(h.errors.map((e) => e.message).join('\n')).not.toContain(MARKER)
      expect(h.errors[0].message).toMatch(/Dropped an invalid incident event \(type EvidenceCollected, sequence 5\)/)
    }
  })

  it('dispatches a duplicated event once', async () => {
    await connect({ duplicate: [1, 5, 9] }, 10)
    expect(sequences()).toEqual(range(1, 10))
  })

  it('rejoins, reads after lastSeen, applies the gap, then reports connected', async () => {
    const afters: number[] = []
    const groupsAtRead: string[][] = []
    let read: () => string[] = () => []
    await connect(
      {
        fetchTimeline: async (_id, after) => {
          afters.push(after)
          groupsAtRead.push(read())
          return timelineAfter(after, 64)
        },
      },
      10,
    )
    read = () => h.groups()
    h.drop()
    expect(states).not.toContain('connected')
    expect(h.groups()).toEqual([])
    await h.publishUntil(20)
    expect(sequences()).toEqual(range(1, 10))

    h.restore()
    await h.settle()
    expect(afters).toEqual([0, 10])
    expect(groupsAtRead.at(-1)).toEqual([`incident:${INCIDENT}`])
    expect(sequences()).toEqual(range(1, 20))
    expect(states.at(-1)).toBe('connected')
    expect(reconnects).toEqual([{ recovered: true, lastSeen: 20 }])
  })

  it('reports an unrecovered gap when the afterSequence read fails', async () => {
    let fail = false
    await connect(
      { fetchTimeline: async (_id, after) => (fail ? Promise.reject(new Error('503')) : timelineAfter(after, 64)) },
      10,
    )
    h.drop()
    fail = true
    h.restore()
    await h.settle()
    expect(reconnects).toEqual([{ recovered: false, lastSeen: 10 }])
  })

  it('fills each gap from the last sequence seen across repeated reconnects, without duplicates', async () => {
    const afters: number[] = []
    await connect({ fetchTimeline: async (_id, after) => (afters.push(after), timelineAfter(after, 64)) }, 5)
    for (const until of [12, 30, 41]) {
      h.drop()
      await h.publishUntil(until)
      h.restore()
      await h.settle()
    }
    expect(afters).toEqual([0, 5, 12, 30])
    expect(reconnects.map((r) => r.lastSeen)).toEqual([12, 30, 41])
    expect(sequences()).toEqual(range(1, 41))
  })

  it('applies live events that overlap the recovered gap once, in order', async () => {
    const held = heldTimeline()
    await connect({ fetchTimeline: held.fetchTimeline }, 10)
    h.drop()
    await h.publishUntil(20)
    h.restore()
    await h.settle()
    // Live events arrive while the gap read is still in flight.
    await h.publishUntil(25)
    held.calls.shift()?.resolve()
    await h.settle()
    expect(sequences()).toEqual(range(1, 25))
    expect(reconnects).toHaveLength(1)
  })

  it('stays quiet about a reconnect overtaken by another drop while its gap fill was in flight', async () => {
    const held = heldTimeline()
    await connect({ fetchTimeline: held.fetchTimeline }, 10)
    h.drop()
    h.restore()
    await h.settle()
    h.drop()
    held.calls.shift()?.resolve()
    await h.settle()
    expect(states).not.toContain('connected')
    expect(reconnects).toEqual([])

    h.restore()
    await h.settle()
    held.calls.shift()?.resolve()
    await h.settle()
    expect(states.at(-1)).toBe('connected')
    expect(reconnects).toHaveLength(1)
    expect(new Set(sequences()).size).toBe(sequences().length)
  })

  it('reports disconnected on stop, never connected afterwards, and delivers nothing more', async () => {
    const held = heldTimeline()
    await connect({ fetchTimeline: held.fetchTimeline }, 3)
    h.drop()
    h.restore()
    await h.settle()
    await h.stream.stop()
    held.calls.shift()?.resolve()
    await h.publishUntil(10)
    expect(states.at(-1)).toBe('disconnected')
    expect(states).not.toContain('connected')
    expect(reconnects).toEqual([])
    expect(sequences()).toEqual(range(1, 3))
  })

  it('rejects joins before start and records nothing', async () => {
    h = harnesses[name]({})
    await expect(h.stream.joinIncident(INCIDENT)).rejects.toThrow('before start() completed')
    await expect(h.stream.joinOverview()).rejects.toThrow('before start() completed')
    expect(h.stream.lastSeen(INCIDENT)).toBe(0)
  })
})
