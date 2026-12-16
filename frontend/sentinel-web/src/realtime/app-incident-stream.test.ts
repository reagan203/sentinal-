import { createAppIncidentStream, hubUrl } from './app-incident-stream'
import { FakeIncidentStream } from './fake-incident-stream'
import { SignalRIncidentStream } from './signalr-incident-stream'

function env(values: { msw?: string; api?: string; hub?: string }) {
  vi.stubEnv('VITE_ENABLE_MSW', values.msw ?? '')
  vi.stubEnv('VITE_API_BASE_URL', values.api ?? '')
  vi.stubEnv('VITE_HUB_URL', values.hub ?? '')
}

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('choosing the incident stream (UI-17)', () => {
  it('uses the fake stream with mock data, whatever the hub settings', async () => {
    env({ msw: 'true', hub: 'http://elsewhere.test/hubs/incidents' })
    const stream = createAppIncidentStream()
    expect(stream).toBeInstanceOf(FakeIncidentStream)
    await stream.stop()
  })

  it('derives the hub from the API base, replacing /api/v1 (the hub is at the server root)', () => {
    env({ api: 'https://sentinel.test/api/v1/' })
    expect(hubUrl()).toBe('https://sentinel.test/hubs/incidents')
    expect(createAppIncidentStream()).toBeInstanceOf(SignalRIncidentStream)
  })

  it('keeps a same-origin API base relative', () => {
    env({ api: '/api/v1' })
    expect(hubUrl()).toBe('/hubs/incidents')
  })

  it('lets VITE_HUB_URL override the derived URL', () => {
    env({ api: 'https://sentinel.test/api/v1', hub: ' https://hub.test/hubs/incidents ' })
    expect(hubUrl()).toBe('https://hub.test/hubs/incidents')
  })

  it.each(['off', 'OFF', 'false', 'none', 'disabled'])('polls when VITE_HUB_URL is %s', (hub) => {
    env({ api: 'https://sentinel.test/api/v1', hub })
    expect(hubUrl()).toBeUndefined()
    expect(() => createAppIncidentStream()).toThrow('turned off')
  })

  it('uses the API default when no API base is set', () => {
    env({})
    expect(hubUrl()).toBe('http://localhost:8080/hubs/incidents')
  })
})
