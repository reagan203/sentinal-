// The SignalR client is downloaded by the first start(); these cover what can happen meanwhile.
import { hubConnectionDouble } from '@/test/hub-connection-double'
import { SignalRIncidentStream } from './signalr-incident-stream'

const connection = vi.hoisted(() => ({ create: vi.fn() }))
vi.mock('./signalr-connection', () => ({ createHubConnection: connection.create }))

const stream = () =>
  new SignalRIncidentStream({
    hubUrl: 'http://localhost:8080/hubs/incidents',
    accessTokenFactory: () => null,
    fetchTimeline: async () => [],
    reconnectDelaysMs: [1, 2],
  })

describe('loading the SignalR client', () => {
  afterEach(() => connection.create.mockReset())

  it('connects once it is loaded, with the configured delays', async () => {
    const hub = hubConnectionDouble()
    connection.create.mockImplementation(hub.create)
    const sut = stream()
    await sut.start()
    await sut.joinOverview()
    expect(connection.create).toHaveBeenCalledWith('http://localhost:8080/hubs/incidents', expect.any(Function), [1, 2])
    await sut.stop()
  })

  it('makes no connection when the screen closes while it loads', async () => {
    const sut = stream()
    const starting = sut.start()
    await sut.stop()
    await starting
    expect(connection.create).not.toHaveBeenCalled()
  })

  it('rejects when it cannot be loaded, and can be started again', async () => {
    connection.create.mockImplementationOnce(() => {
      throw new Error('no client')
    })
    const sut = stream()
    await expect(sut.start()).rejects.toThrow('no client')
    connection.create.mockImplementation(hubConnectionDouble().create)
    await expect(sut.start()).resolves.toBeUndefined()
    await sut.stop()
  })
})
