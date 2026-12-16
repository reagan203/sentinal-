import { buildTimeline, IDS } from '@/mocks/fixtures'
import { hubConnectionDouble } from '@/test/hub-connection-double'
import type { IncidentEventEnvelope } from './events.schema'
import type { ConnectionState } from './incident-stream'
import { redactTokens } from './redact-tokens'
import { HUB, SignalRIncidentStream, type SignalRIncidentStreamOptions } from './signalr-incident-stream'

const INCIDENT = IDS.incident
const OTHER = '7b1e3c0a-4d2f-4a8e-9b61-000000000002'
const TOKEN = 'eyJhbGciOiJIUzI1NiJ9.c2VjcmV0LXRva2Vu.c2lnbmF0dXJl'
const events = buildTimeline()
const bySequence = (sequence: number) => events[sequence - 1]

let hub: ReturnType<typeof hubConnectionDouble>
let stream: SignalRIncidentStream
let received: IncidentEventEnvelope[]
let states: ConnectionState[]
let errors: Error[]
let reads: number[]

function create(options: Partial<SignalRIncidentStreamOptions> = {}) {
  hub = hubConnectionDouble()
  received = []
  states = []
  errors = []
  reads = []
  stream = new SignalRIncidentStream({
    hubUrl: 'http://localhost:8080/hubs/incidents',
    accessTokenFactory: () => TOKEN,
    createConnection: hub.create,
    fetchTimeline: async (_id, after) => {
      reads.push(after)
      return []
    },
    onError: (error) => errors.push(error),
    ...options,
  })
  stream.onAny((event) => received.push(event))
  stream.onConnectionChange((state) => states.push(state))
  return stream
}

const flush = async () => {
  for (let i = 0; i < 10; i += 1) await Promise.resolve()
}

afterEach(async () => {
  await stream?.stop()
})

describe('hub contract (src/Sentinel.Api/Hubs/IncidentHub.cs)', () => {
  it('uses the hub names and listens to the generic event method only', async () => {
    create()
    await stream.start()
    expect(hub.control.url).toBe('http://localhost:8080/hubs/incidents')
    expect(HUB.path).toBe('/hubs/incidents')
    // Listening to both the typed and the generic method would deliver every event twice.
    expect(hub.listenedMethods()).toEqual(['IncidentEvent'])
  })

  it('joins the incident group by UUID before reading the timeline', async () => {
    create({
      fetchTimeline: async (_id, after) => {
        reads.push(after)
        expect(hub.groups()).toEqual([`incident:${INCIDENT}`])
        return []
      },
    })
    await stream.start()
    await stream.joinIncident(INCIDENT)
    expect(hub.invocations.map((i) => [i.method, i.args])).toEqual([['JoinIncident', [INCIDENT]]])
    expect(reads).toEqual([0])
  })

  it('joins and leaves the overview group, and leaves an incident group', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    await stream.joinIncident(INCIDENT)
    await stream.leaveIncident(INCIDENT)
    await stream.leaveOverview()
    expect(hub.invocations.map((i) => i.method)).toEqual(['JoinOverview', 'JoinIncident', 'LeaveIncident', 'LeaveOverview'])
    expect(hub.groups()).toEqual([])
  })
})

describe('routing', () => {
  const detected = (incidentId: string, sequence = 1) => ({ ...bySequence(1), incidentId, sequence })

  it('dispatches overview events of any incident, and ignores other types sent to the overview', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    hub.send('overview', detected(OTHER))
    hub.send('overview', { ...bySequence(5), incidentId: OTHER })
    expect(received.map((e) => [e.incidentId, e.type])).toEqual([[OTHER, 'IncidentDetected']])
  })

  it('dispatches an event that reaches both the incident and the overview group once', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    await stream.joinIncident(INCIDENT)
    hub.send(`incident:${INCIDENT}`, bySequence(1))
    hub.send('overview', bySequence(1))
    await flush()
    expect(received.map((e) => e.sequence)).toEqual([1])
  })

  it('ignores events of incidents it has not joined', async () => {
    create()
    await stream.start()
    await stream.joinIncident(INCIDENT)
    hub.send(`incident:${INCIDENT}`, { ...bySequence(1), incidentId: OTHER })
    expect(received).toEqual([])
  })
})

describe('connection state', () => {
  it('maps onreconnecting to reconnecting, and rejoins every group on onreconnected', async () => {
    create()
    await stream.start()
    await stream.joinOverview()
    await stream.joinIncident(INCIDENT)
    hub.drop()
    expect(states).toEqual(['reconnecting'])
    hub.restore()
    await flush()
    expect(hub.groups()).toEqual([`incident:${INCIDENT}`, 'overview'])
    expect(states).toEqual(['reconnecting', 'connected'])
  })

  it('holds a join made while reconnecting and completes it when the connection is back', async () => {
    create()
    await stream.start()
    hub.drop()
    await stream.joinIncident(INCIDENT)
    expect(hub.invocations).toEqual([])
    hub.restore()
    await flush()
    expect(hub.groups()).toEqual([`incident:${INCIDENT}`])
    expect(reads).toEqual([0])
  })

  it('reports unrecovered when a group cannot be rejoined', async () => {
    const results: boolean[] = []
    create()
    stream.onReconnected(({ recovered }) => results.push(recovered))
    await stream.start()
    await stream.joinIncident(INCIDENT)
    hub.drop()
    hub.control.invokeError = (method) => (method === 'JoinIncident' ? new Error('Hub method failed') : undefined)
    hub.restore()
    await flush()
    expect(results).toEqual([false])
  })

  it('maps onclose to disconnected; the stream is finished and screens poll', async () => {
    const reconnected = vi.fn()
    create()
    stream.onReconnected(reconnected)
    await stream.start()
    await stream.joinIncident(INCIDENT)
    hub.drop()
    hub.close()
    expect(states).toEqual(['reconnecting', 'disconnected'])
    await expect(stream.joinIncident(OTHER)).rejects.toThrow('before start() completed')
    hub.restore()
    await flush()
    expect(reconnected).not.toHaveBeenCalled()
    expect(states.at(-1)).toBe('disconnected')
  })


  it('rejects a failed join, records nothing, and lets the caller join again', async () => {
    create()
    await stream.start()
    hub.control.invokeError = () => new Error('Hub method failed')
    await expect(stream.joinIncident(INCIDENT)).rejects.toThrow('Hub method failed')
    expect(reads).toEqual([])
    hub.control.invokeError = undefined
    await stream.joinIncident(INCIDENT)
    expect(reads).toEqual([0])
  })

  it('stops the connection once, reports disconnected, and delivers nothing afterwards', async () => {
    create()
    await stream.start()
    await stream.joinIncident(INCIDENT)
    await stream.stop()
    expect(hub.connection.stop).toHaveBeenCalledTimes(1)
    expect(states).toEqual(['disconnected'])
    hub.control.connected = true
    hub.send(`incident:${INCIDENT}`, bySequence(1))
    expect(received).toEqual([])
  })
})

describe('the access token', () => {
  it('is given to SignalR through the token factory, empty when signed out', async () => {
    let token: string | null = TOKEN
    create({ accessTokenFactory: () => token })
    await stream.start()
    expect(await hub.control.tokenFactory?.()).toBe(TOKEN)
    token = null
    expect(await hub.control.tokenFactory?.()).toBe('')
  })

  it('is never logged, whatever goes wrong', async () => {
    const spies = (['log', 'info', 'warn', 'error', 'debug'] as const).map((method) =>
      vi.spyOn(console, method).mockImplementation(() => undefined),
    )
    try {
      // No onError: the default logs to the console.
      create({ onError: undefined })
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      hub.control.startError = new Error(`WebSocket failed: ws://h/hubs/incidents?access_token=${TOKEN}`)
      await stream.start()
      hub.control.startError = undefined
      await vi.advanceTimersByTimeAsync(0)
      vi.useRealTimers()
      await stream.joinIncident(INCIDENT)
      hub.send(`incident:${INCIDENT}`, { ...bySequence(2), payload: { token: TOKEN } })
      hub.control.invokeError = () => new Error(`Authorization: Bearer ${TOKEN}`)
      hub.drop(new Error(`closed: access_token=${TOKEN}`))
      hub.restore()
      await flush()
      hub.close(new Error(`access_token=${TOKEN}`))

      const logged = spies.flatMap((spy) => spy.mock.calls.flat()).map((arg) => (arg instanceof Error ? arg.message : String(arg)))
      expect(logged.length).toBeGreaterThan(0)
      expect(logged.join('\n')).not.toContain(TOKEN)
    } finally {
      for (const spy of spies) spy.mockRestore()
    }
  })

  it('is redacted from URLs and headers', () => {
    expect(redactTokens(`wss://h/hubs/incidents?id=1&access_token=${TOKEN}&x=2`)).toBe(
      'wss://h/hubs/incidents?id=1&access_token=[redacted]&x=2',
    )
    expect(redactTokens(`Authorization: Bearer ${TOKEN}`)).toBe('Authorization: Bearer [redacted]')
  })
})

describe('a failed first connection', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  })
  afterEach(() => {
    vi.useRealTimers()
  })

  it('retries with the reconnect backoff, holding joins, and reports connected once it is up', async () => {
    const results: boolean[] = []
    create()
    stream.onReconnected(({ recovered }) => results.push(recovered))
    hub.control.startError = new Error('Failed to fetch')
    await stream.start()
    expect(states).toEqual(['reconnecting'])
    // A join made while retrying is held, not sent.
    await stream.joinIncident(INCIDENT)
    await stream.joinOverview()
    expect(hub.invocations).toEqual([])

    await vi.advanceTimersByTimeAsync(0) // second attempt, at 0 s
    await vi.advanceTimersByTimeAsync(1_999)
    expect(hub.connection.start).toHaveBeenCalledTimes(2)
    hub.control.startError = undefined
    await vi.advanceTimersByTimeAsync(1) // third attempt, 2 s later
    expect(hub.connection.start).toHaveBeenCalledTimes(3)
    expect(hub.groups()).toEqual([`incident:${INCIDENT}`, 'overview'])
    expect(reads).toEqual([0])
    expect(states).toEqual(['reconnecting', 'connected'])
    expect(results).toEqual([true])
  })

  it('gives up after the last delay: disconnected, and the screens poll', async () => {
    create()
    hub.control.startError = new Error('Failed to fetch')
    await stream.start()
    await vi.advanceTimersByTimeAsync(0 + 2_000 + 5_000 + 10_000 + 20_000 + 30_000)
    expect(hub.connection.start).toHaveBeenCalledTimes(7)
    expect(states).toEqual(['reconnecting', 'disconnected'])
    await expect(stream.joinIncident(INCIDENT)).rejects.toThrow('before start() completed')
    await vi.advanceTimersByTimeAsync(60_000)
    expect(hub.connection.start).toHaveBeenCalledTimes(7)
  })

  it('stop() cancels a pending retry', async () => {
    create()
    hub.control.startError = new Error('Failed to fetch')
    await stream.start()
    await vi.advanceTimersByTimeAsync(0)
    expect(hub.connection.start).toHaveBeenCalledTimes(2)
    await stream.stop()
    hub.control.startError = undefined
    await vi.advanceTimersByTimeAsync(60_000)
    expect(hub.connection.start).toHaveBeenCalledTimes(2)
    expect(states).toEqual(['reconnecting', 'disconnected'])
  })
})
