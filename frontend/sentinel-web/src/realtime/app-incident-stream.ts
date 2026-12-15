import { getAccessToken, getApiBaseUrl } from '@/api/http'
import { createIncidentStream } from './create-incident-stream'
import type { FakeIncidentStream } from './fake-incident-stream'
import type { IncidentStream } from './incident-stream'

/**
 * What a screen tells the user about live updates. 'disconnected' and 'reconnecting' follow the
 * hub; 'synced' means a reconnect has read back every missed event; 'unavailable' means the screen
 * is polling (no stream, or a reconnect could not recover the gap).
 */
export type LiveStatus = 'connecting' | 'live' | 'disconnected' | 'reconnecting' | 'synced' | 'unavailable'
export type CreateStream = () => IncidentStream

/** How often screens poll the API while there is no live stream. */
export const FALLBACK_REFRESH_MS = 30_000

/** True when the app runs on MSW. The fake stream must never be mixed with a real backend. */
export function usingMockData(): boolean {
  return import.meta.env.DEV && import.meta.env.VITE_ENABLE_MSW === 'true'
}

/** VITE_HUB_URL values that turn the hub off, so the screens poll. */
const HUB_OFF = new Set(['off', 'false', 'none', 'disabled'])

/**
 * Where the incident hub is: VITE_HUB_URL when set (an override), nothing when it says "off",
 * otherwise the API's origin + /hubs/incidents. The hub is mapped at the server root
 * (IncidentHub.Path), so a trailing /api/v1 is replaced, not appended to.
 */
export function hubUrl(): string | undefined {
  const configured = import.meta.env.VITE_HUB_URL?.trim()
  if (configured) return HUB_OFF.has(configured.toLowerCase()) ? undefined : configured
  return `${getApiBaseUrl().replace(/\/api\/v1$/i, '')}/hubs/incidents`
}

/**
 * Mock data: the fake stream. Otherwise the SignalR hub (see hubUrl). With the hub turned off,
 * this throws and the screens poll the REST API.
 */
export const createAppIncidentStream: CreateStream = () => {
  // DEV is checked inline so a production build drops the mock-mode branch entirely.
  if (!import.meta.env.DEV || !usingMockData()) {
    const url = hubUrl()
    if (!url) throw new Error('The incident hub is turned off (VITE_HUB_URL=off); polling instead.')
    return createIncidentStream('real', { hubUrl: url, accessTokenFactory: getAccessToken })
  }
  const stream = createIncidentStream('fake')
  // Mock mode only (never in a production build): lets a tester drop and restore the connection
  // from the browser console with __sentinelStreams.forEach((s) => s.simulateInterruption()).
  const registry = ((globalThis as { __sentinelStreams?: Set<FakeIncidentStream> }).__sentinelStreams ??= new Set())
  registry.add(stream)
  const stop = stream.stop.bind(stream)
  stream.stop = async () => {
    registry.delete(stream)
    await stop()
  }
  return stream
}
