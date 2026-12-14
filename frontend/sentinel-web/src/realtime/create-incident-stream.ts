import { FakeIncidentStream, type FakeIncidentStreamOptions } from './fake-incident-stream'
import type { IncidentStream } from './incident-stream'

export type IncidentStreamMode = 'fake' | 'real'

/**
 * The DEV guard lets production builds drop the fake stream and its fixtures, like MSW.
 * The real stream needs @microsoft/signalr and a token from the auth layer (UI-06).
 */
export function createIncidentStream(mode: 'fake', options?: FakeIncidentStreamOptions): FakeIncidentStream
export function createIncidentStream(mode: IncidentStreamMode, options?: FakeIncidentStreamOptions): IncidentStream
export function createIncidentStream(
  mode: IncidentStreamMode,
  options?: FakeIncidentStreamOptions,
): IncidentStream {
  if (import.meta.env.DEV && mode === 'fake') return new FakeIncidentStream(options)
  throw new Error(
    mode === 'fake'
      ? 'The fake incident stream is only available in development and tests.'
      : 'The real SignalR incident stream is not implemented yet.',
  )
}
