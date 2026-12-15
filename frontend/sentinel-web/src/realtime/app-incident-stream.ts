import { createIncidentStream } from './create-incident-stream'
import type { IncidentStream } from './incident-stream'

export type LiveStatus = 'connecting' | 'live' | 'unavailable'
export type CreateStream = () => IncidentStream

/** How often screens poll the API while there is no live stream. */
export const FALLBACK_REFRESH_MS = 30_000

/** True when the app runs on MSW. The fake stream must never be mixed with a real backend. */
export function usingMockData(): boolean {
  return import.meta.env.DEV && import.meta.env.VITE_ENABLE_MSW === 'true'
}

/** Throws until the real SignalR stream exists; screens then fall back to polling. */
export const createAppIncidentStream: CreateStream = () => createIncidentStream(usingMockData() ? 'fake' : 'real')
