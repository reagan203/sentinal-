import { http, HttpResponse } from 'msw'
import { buildTimeline, IDS } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import { createIncidentStream } from './create-incident-stream'
import { SignalRIncidentStream } from './signalr-incident-stream'
import type { IncidentEventEnvelope } from './events.schema'
import type { FakeIncidentStream, FakeIncidentStreamOptions } from './fake-incident-stream'
import { overviewEventTypes } from './incident-stream'
import { loadReplay, rawReplayEvents } from './replay'

const INCIDENT = IDS.incident
const rawHappyPathEvents = rawReplayEvents('happy')
const LAST_OFFSET = 46_250
const range = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => from + i)
const offsetOf = (sequence: number) => rawHappyPathEvents[sequence - 1].offsetMs

let stream: FakeIncidentStream
let received: IncidentEventEnvelope[]
let errors: unknown[]
const sequences = () => received.map((event) => event.sequence)

function create(options: FakeIncidentStreamOptions = {}) {
  received = []
  errors = []
  stream = createIncidentStream('fake', { onError: (error) => errors.push(error), ...options })
  stream.onAny((event) => received.push(event))
  return stream
}

/** In-memory stand-in for the timeline API that records how it was called. */
function timelineStub() {
  return vi.fn(async (_incidentId: string, afterSequence: number) =>
    buildTimeline().filter((event) => event.sequence > afterSequence),
  )
}

beforeEach(() => {
  // Only the replay timers are faked, so MSW can still answer real requests.
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
})

afterEach(async () => {
  await stream.stop()
  vi.useRealTimers()
})

describe('replay', () => {
  it('dispatches the 64 events in order with generated envelope fields', async () => {
    create()
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)

    expect(sequences()).toEqual(range(1, 64))
    expect(received.map((e) => e.type)).toEqual(rawHappyPathEvents.map((e) => e.type))
    expect(received.every((e) => e.incidentId === INCIDENT && e.incidentKey === 'INC-1042')).toBe(true)
    expect(received[0].occurredAt).toBe('2026-11-28T14:31:05.000Z')
    expect(received[1].occurredAt).toBe('2026-11-28T14:31:05.400Z')
    expect(received[63].occurredAt).toBe('2026-11-28T14:31:51.250Z')
    expect(errors).toEqual([])
  })

  it.each([1, 10] as const)('honours every offset at %ix', async (speed) => {
    create({ speed })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    let now = 0
    for (const [index, { offsetMs }] of rawHappyPathEvents.entries()) {
      const due = offsetMs / speed
      if (due > now) {
        await vi.advanceTimersByTimeAsync(due - now - 1)
        expect(received).toHaveLength(index)
      }
      await vi.advanceTimersByTimeAsync(due > now ? 1 : 0)
      now = due
      expect(received.length).toBeGreaterThan(index)
    }
    expect(now).toBe(LAST_OFFSET / speed)
  })

  it('never dispatches an event that fails validation, live or recovered', async () => {
    const replay = loadReplay('happy').slice(0, 4)
    replay[1] = { ...replay[1], envelope: { ...replay[1].envelope, payload: { from: 'Nowhere' } } }
    create({ replay, fetchTimeline: async (_id, after) => replay.map((i) => i.envelope).filter((e) => e.sequence > after) })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(1_000)

    expect(sequences()).toEqual([1, 3, 4])
    expect(errors.length).toBeGreaterThan(0)
  })

  it('keeps the failure path separate from the 64 events', async () => {
    create({ scenario: 'failure' })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(499)
    expect(received.map((e) => e.type)).toEqual(['RollbackTriggered'])
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(received.map((e) => [e.sequence, e.type])).toEqual([
      [1, 'RollbackTriggered'],
      [2, 'IncidentEscalated'],
    ])
  })
})

describe('recovery', () => {
  it('drops duplicates', async () => {
    const fetchTimeline = timelineStub()
    create({ faults: { duplicate: [1, 5, 64] }, fetchTimeline })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual(range(1, 64))
    // Only the initial read on joining; duplicates never trigger a recovery.
    expect(fetchTimeline.mock.calls).toEqual([[INCIDENT, 0]])
  })

  it('fills a sequence gap from the timeline API, then resumes live', async () => {
    const requested: (string | null)[] = []
    const record = ({ request }: { request: Request }) => {
      const url = new URL(request.url)
      if (url.pathname.endsWith('/timeline')) requested.push(url.searchParams.get('afterSequence'))
    }
    server.events.on('request:start', record)
    create({ faults: { lose: [5, 6] } })
    await stream.start()
    await stream.joinIncident(INCIDENT)

    await vi.advanceTimersByTimeAsync(offsetOf(6))
    expect(sequences()).toEqual(range(1, 4))
    await vi.advanceTimersByTimeAsync(offsetOf(7) - offsetOf(6))
    await vi.waitFor(() => expect(sequences()).toEqual(range(1, 7)))
    expect(requested).toEqual(['0', '4'])

    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual(range(1, 64))
    expect(requested).toEqual(['0', '4'])
    server.events.removeListener('request:start', record)
  })

  it('holds live events that arrive while the timeline is loading', async () => {
    let release = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    create({
      faults: { lose: [2] },
      fetchTimeline: async (_id, after) => {
        const snapshot = buildTimeline().filter((e) => e.sequence > after && e.sequence <= 3)
        // The initial read on joining is not held back.
        if (after > 0) await gate
        return snapshot
      },
    })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(5))
    expect(sequences()).toEqual([1])
    release()
    await vi.advanceTimersByTimeAsync(0)
    expect(sequences()).toEqual(range(1, 5))
  })

  it('retries on the next event when the timeline request fails', async () => {
    create({ faults: { lose: [2] } })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    // Fail the gap recovery, not the initial read on joining.
    server.use(http.get('*/api/v1/incidents/:id/timeline', () => HttpResponse.json({ title: 'Down', status: 503 }, { status: 503 }), { once: true }))
    await vi.advanceTimersByTimeAsync(offsetOf(3))
    await vi.waitFor(() => expect(errors).toHaveLength(1))
    expect(sequences()).toEqual([1])
    await vi.advanceTimersByTimeAsync(offsetOf(4) - offsetOf(3))
    await vi.waitFor(() => expect(sequences()).toEqual(range(1, 4)))
  })

  it('reads the timeline on joining, before the first replay event, without revealing the future', async () => {
    const groupsAtFetch: (readonly string[])[] = []
    const stub = timelineStub()
    create({
      fetchTimeline: (id, after) => {
        groupsAtFetch.push(stream.hubGroups)
        return stub(id, after)
      },
    })
    await stream.start()
    await stream.joinIncident(INCIDENT)

    expect(stub.mock.calls).toEqual([[INCIDENT, 0]])
    expect(groupsAtFetch).toEqual([[`incident:${INCIDENT}`]])
    // The mocked timeline holds all 64 events, but none has happened yet.
    expect(sequences()).toEqual([])

    await vi.advanceTimersByTimeAsync(offsetOf(10))
    expect(sequences()).toEqual(range(1, 10))
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual(range(1, 64))
    expect(stub).toHaveBeenCalledTimes(1)
  })

  it('reconnects, rejoins, recovers in order and resumes live replay', async () => {
    const groupsAtFetch: (readonly string[])[] = []
    const stub = timelineStub()
    create({
      fetchTimeline: (id, after) => {
        groupsAtFetch.push(stream.hubGroups)
        return stub(id, after)
      },
    })
    const seenAtReconnect: number[] = []
    stream.onReconnected(() => seenAtReconnect.push(stream.lastSeen(INCIDENT)))
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(10))

    stream.simulateInterruption()
    expect(stream.hubGroups).toEqual([])
    await vi.advanceTimersByTimeAsync(offsetOf(20) - offsetOf(10))
    expect(sequences()).toEqual(range(1, 10))

    await stream.simulateReconnect()
    expect(stub.mock.calls).toEqual([
      [INCIDENT, 0],
      [INCIDENT, 10],
    ])
    expect(groupsAtFetch).toEqual([[`incident:${INCIDENT}`], [`incident:${INCIDENT}`]])
    expect(sequences()).toEqual(range(1, 20))
    expect(seenAtReconnect).toEqual([20])

    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual(range(1, 64))
    expect(stub).toHaveBeenCalledTimes(2)
  })
})

describe('lifecycle', () => {
  it('rejects joinIncident before start, and records nothing', async () => {
    create()
    await expect(stream.joinIncident(INCIDENT)).rejects.toThrow(
      'joinIncident() was called before start() completed. Await start() first.',
    )
    expect(stream.lastSeen(INCIDENT)).toBe(0)
    await stream.start()
    expect(stream.hubGroups).toEqual([])
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(received).toEqual([])
  })

  it('rejects joinOverview before start, and records nothing', async () => {
    create()
    await expect(stream.joinOverview()).rejects.toThrow(
      'joinOverview() was called before start() completed. Await start() first.',
    )
    await stream.start()
    expect(stream.hubGroups).toEqual([])
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(received).toEqual([])
  })

  it('rejects joins after stop', async () => {
    create()
    await stream.start()
    await stream.stop()
    await expect(stream.joinIncident(INCIDENT)).rejects.toThrow('before start()')
    await expect(stream.joinOverview()).rejects.toThrow('before start()')
  })

  it('joins both groups once started', async () => {
    create()
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await stream.joinOverview()
    expect(stream.hubGroups).toEqual([`incident:${INCIDENT}`, 'overview'])
  })

  it('keeps a join made during an interruption and completes it on reconnect', async () => {
    const stub = timelineStub()
    create({ fetchTimeline: stub })
    await stream.start()
    await vi.advanceTimersByTimeAsync(offsetOf(3))
    stream.simulateInterruption()
    await stream.joinIncident(INCIDENT)
    expect(stub).not.toHaveBeenCalled()
    await stream.simulateReconnect()
    expect(stub.mock.calls).toEqual([[INCIDENT, 0]])
    expect(sequences()).toEqual(range(1, 3))
  })
})

describe('groups and listeners', () => {
  it('sends only overview event types to the overview group', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual(
      buildTimeline().filter((e) => (overviewEventTypes as ReadonlySet<string>).has(e.type)).map((e) => e.sequence),
    )
    expect(received).toHaveLength(17)
  })

  it('dispatches once when both groups are joined, and stops after leaving', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(15))
    expect(sequences()).toEqual(range(1, 15))
    await stream.leaveIncident(INCIDENT)
    await stream.leaveOverview()
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(received).toHaveLength(15)
  })

  it('removes listeners on unsubscribe', async () => {
    create()
    const typed = vi.fn()
    const any = vi.fn()
    const reconnected = vi.fn()
    const unsubscribe = [stream.on('EvidenceCollected', typed), stream.onAny(any), stream.onReconnected(reconnected)]
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(6))
    expect(typed).toHaveBeenCalledTimes(2)
    unsubscribe.forEach((off) => off())
    stream.simulateInterruption()
    await stream.simulateReconnect()
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(typed).toHaveBeenCalledTimes(2)
    expect(any).toHaveBeenCalledTimes(6)
    expect(reconnected).not.toHaveBeenCalled()
  })

  it('stops cleanly, even during a recovery, and can start again', async () => {
    let release = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    create({ faults: { lose: [2] }, fetchTimeline: async (_id, after) => (after > 0 && (await gate), buildTimeline()) })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(3))
    await stream.stop()
    expect(vi.getTimerCount()).toBe(0)
    release()
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual([1])

    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(LAST_OFFSET)
    expect(sequences()).toEqual([1, ...range(1, 64)])
  })

  it('creates the SignalR stream for the real mode', () => {
    create()
    expect(createIncidentStream('real', { hubUrl: '/hubs/incidents', accessTokenFactory: () => null })).toBeInstanceOf(SignalRIncidentStream)
  })
})

describe('UI-T33: connection state and gap recovery', () => {
  /** A timeline whose reads after the first (the join) the test answers by hand, to hold a gap fill in flight. */
  function heldTimeline() {
    const calls: { after: number; resolve: () => void }[] = []
    const answer = (after: number) => buildTimeline().filter((event) => event.sequence > after)
    let joined = false
    const fetchTimeline = vi.fn(async (_id: string, after: number) => {
      if (!joined) {
        joined = true
        return answer(after)
      }
      return new Promise<ReturnType<typeof buildTimeline>>((resolve) => calls.push({ after, resolve: () => resolve(answer(after)) }))
    })
    return { calls, fetchTimeline }
  }

  async function liveUntil(sequence: number, options: FakeIncidentStreamOptions = {}) {
    create(options)
    const states: string[] = []
    const results: { recovered: boolean; lastSeen: number }[] = []
    stream.onConnectionChange((state) => states.push(state))
    stream.onReconnected(({ recovered }) => results.push({ recovered, lastSeen: stream.lastSeen(INCIDENT) }))
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await vi.advanceTimersByTimeAsync(offsetOf(sequence))
    return { states, results }
  }

  it('reports disconnected, reconnecting, then connected only after the gap is applied', async () => {
    const stub = timelineStub()
    const { states, results } = await liveUntil(10, { fetchTimeline: stub })
    stream.simulateInterruption()
    expect(states).toEqual(['disconnected'])
    await vi.advanceTimersByTimeAsync(offsetOf(20) - offsetOf(10))

    await stream.simulateReconnect()
    expect(states).toEqual(['disconnected', 'reconnecting', 'connected'])
    expect(stub).toHaveBeenLastCalledWith(INCIDENT, 10)
    expect(results).toEqual([{ recovered: true, lastSeen: 20 }])
    expect(sequences()).toEqual(range(1, 20))
  })

  it('reports an unrecovered gap when the afterSequence read fails', async () => {
    let fail = false
    const stub = timelineStub()
    const { states, results } = await liveUntil(10, {
      fetchTimeline: (id, after) => (fail ? Promise.reject(new Error('503')) : stub(id, after)),
    })
    stream.simulateInterruption()
    fail = true
    await stream.simulateReconnect()
    expect(states.at(-1)).toBe('connected')
    expect(results).toEqual([{ recovered: false, lastSeen: 10 }])
    expect(errors).toHaveLength(1)
  })

  it('fills each gap from the last sequence seen across repeated reconnects, without duplicates', async () => {
    const stub = timelineStub()
    const { results } = await liveUntil(5, { fetchTimeline: stub })
    for (const until of [12, 30, 41]) {
      stream.simulateInterruption()
      await vi.advanceTimersByTimeAsync(offsetOf(until) - offsetOf(stream.lastSeen(INCIDENT)))
      await stream.simulateReconnect()
    }
    expect(stub.mock.calls.map(([, after]) => after)).toEqual([0, 5, 12, 30])
    expect(results.map((result) => result.lastSeen)).toEqual([12, 30, 41])
    expect(sequences()).toEqual(range(1, 41))
  })

  it('applies live events that overlap the recovered gap once, in order', async () => {
    const held = heldTimeline()
    await liveUntil(1, { fetchTimeline: held.fetchTimeline })
    await vi.advanceTimersByTimeAsync(offsetOf(10) - offsetOf(1))
    stream.simulateInterruption()
    await vi.advanceTimersByTimeAsync(offsetOf(20) - offsetOf(10))

    const reconnect = stream.simulateReconnect()
    // Live events keep arriving while the gap read is in flight.
    await vi.advanceTimersByTimeAsync(offsetOf(25) - offsetOf(20))
    held.calls.shift()?.resolve()
    await reconnect
    expect(sequences()).toEqual(range(1, 25))
  })

  it('stays quiet about a reconnect that was interrupted while its gap fill was in flight', async () => {
    const held = heldTimeline()
    const { states, results } = await liveUntil(1, { fetchTimeline: held.fetchTimeline })
    await vi.advanceTimersByTimeAsync(offsetOf(10) - offsetOf(1))
    stream.simulateInterruption()

    const first = stream.simulateReconnect()
    stream.simulateInterruption()
    held.calls.shift()?.resolve()
    await first
    expect(states).toEqual(['disconnected', 'reconnecting', 'disconnected'])
    expect(results).toEqual([])

    const second = stream.simulateReconnect()
    held.calls.shift()?.resolve()
    await second
    expect(states.at(-1)).toBe('connected')
    expect(results).toHaveLength(1)
    expect(new Set(sequences()).size).toBe(sequences().length)
  })

  it('never reports connected after stop, even with a reconnect in flight', async () => {
    const held = heldTimeline()
    const { states, results } = await liveUntil(1, { fetchTimeline: held.fetchTimeline })
    stream.simulateInterruption()
    const reconnect = stream.simulateReconnect()
    await stream.stop()
    held.calls.shift()?.resolve()
    await reconnect
    expect(states).toEqual(['disconnected', 'reconnecting', 'disconnected'])
    expect(results).toEqual([])
  })
})
