import { act } from '@testing-library/react'
import type { IncidentEventEnvelope } from '@/realtime/events.schema'
import type { ConnectionState, IncidentStream } from '@/realtime/incident-stream'

/** A stream the test drives by hand, recording what is subscribed. */
export function controllableStream() {
  const handlers = new Map<string, Set<(event: never) => void>>()
  const add = (key: string, handler: (event: never) => void) => {
    const set = handlers.get(key) ?? new Set()
    handlers.set(key, set.add(handler))
    return () => void set.delete(handler)
  }
  const stream = {
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    joinIncident: vi.fn(async () => undefined),
    leaveIncident: vi.fn(async () => undefined),
    joinOverview: vi.fn(async () => undefined),
    leaveOverview: vi.fn(async () => undefined),
    on: vi.fn((type: string, handler: (event: never) => void) => add(type, handler)),
    onAny: vi.fn((handler: (event: never) => void) => add('any', handler)),
    onReconnected: vi.fn((callback: (result: { recovered: boolean }) => void) => add('reconnected', callback)),
    onConnectionChange: vi.fn((callback: (state: ConnectionState) => void) => add('connection', callback)),
  } satisfies IncidentStream
  return {
    stream,
    subscriptions: () => [...handlers].filter(([, set]) => set.size > 0).map(([key]) => key),
    emit: (key: string, event?: IncidentEventEnvelope) =>
      act(async () => handlers.get(key)?.forEach((handler) => handler(event as never))),
    /** Reports a hub connection change, as the stream does on interruption and reconnect. */
    connection: (state: ConnectionState) =>
      act(async () => handlers.get('connection')?.forEach((handler) => handler(state as never))),
    /** Finishes a reconnect; `recovered` is false when the missed events could not be read. */
    reconnected: (recovered = true) =>
      act(async () => handlers.get('reconnected')?.forEach((handler) => handler({ recovered } as never))),
  }
}
