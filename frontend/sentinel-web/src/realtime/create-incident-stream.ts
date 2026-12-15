import { FakeIncidentStream, type FakeIncidentStreamOptions } from './fake-incident-stream'
import type { IncidentStream } from './incident-stream'
import { SignalRIncidentStream, type SignalRIncidentStreamOptions } from './signalr-incident-stream'

export type IncidentStreamMode = 'fake' | 'real'

/**
 * The DEV guard lets production builds drop the fake stream and its fixtures, like MSW.
 * The real stream is the SignalR client of /hubs/incidents (UI-17).
 */
export function createIncidentStream(mode: 'fake', options?: FakeIncidentStreamOptions): FakeIncidentStream
export function createIncidentStream(mode: 'real', options: SignalRIncidentStreamOptions): SignalRIncidentStream
export function createIncidentStream(
  mode: IncidentStreamMode,
  options?: FakeIncidentStreamOptions | SignalRIncidentStreamOptions,
): IncidentStream {
  if (mode === 'real') return new SignalRIncidentStream(options as SignalRIncidentStreamOptions)
  if (import.meta.env.DEV || import.meta.env.MODE === 'e2e') return new FakeIncidentStream(options as FakeIncidentStreamOptions | undefined)
  throw new Error('The fake incident stream is only available in development and tests.')
}
