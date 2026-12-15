import type { HubConnectionLike } from '@/realtime/signalr-incident-stream'

/**
 * A HubConnection the test drives by hand. It keeps the server's view of the groups (lost on a
 * drop, like real SignalR), records every invoke, and pushes events only to joined groups.
 */
export function hubConnectionDouble() {
  const handlers = new Map<string, ((...args: unknown[]) => void)[]>()
  const reconnecting: ((error?: Error) => void)[] = []
  const reconnected: ((connectionId?: string) => void)[] = []
  const closed: ((error?: Error) => void)[] = []
  const groups = new Set<string>()
  const invocations: { method: string; args: unknown[]; groupsBefore: string[] }[] = []
  const control = {
    connected: false,
    startError: undefined as Error | undefined,
    invokeError: undefined as ((method: string) => Error | undefined) | undefined,
    tokenFactory: undefined as (() => Promise<string>) | undefined,
    url: undefined as string | undefined,
    stopped: 0,
  }

  const connection: HubConnectionLike = {
    start: vi.fn(async () => {
      if (control.startError) throw control.startError
      control.connected = true
      // Real SignalR reads the token when it negotiates.
      await control.tokenFactory?.()
    }),
    stop: vi.fn(async () => {
      control.stopped += 1
      const wasConnected = control.connected
      control.connected = false
      groups.clear()
      if (wasConnected) for (const callback of closed) callback()
    }),
    invoke: vi.fn(async (method: string, ...args: unknown[]) => {
      invocations.push({ method, args, groupsBefore: [...groups] })
      const error = control.invokeError?.(method)
      if (error) throw error
      if (!control.connected) throw new Error('Cannot send data if the connection is not in the Connected state.')
      if (method === 'JoinIncident') groups.add(`incident:${String(args[0])}`)
      if (method === 'LeaveIncident') groups.delete(`incident:${String(args[0])}`)
      if (method === 'JoinOverview') groups.add('overview')
      if (method === 'LeaveOverview') groups.delete('overview')
      return undefined
    }),
    on: vi.fn((method: string, handler: (...args: unknown[]) => void) => {
      handlers.set(method, [...(handlers.get(method) ?? []), handler])
    }),
    onreconnecting: (callback) => void reconnecting.push(callback),
    onreconnected: (callback) => void reconnected.push(callback),
    onclose: (callback) => void closed.push(callback),
  }

  return {
    connection,
    control,
    groups: () => [...groups].sort(),
    invocations,
    /** Factory for SignalRIncidentStreamOptions.createConnection. */
    create: (url: string, tokenFactory: () => Promise<string>) => {
      control.url = url
      control.tokenFactory = tokenFactory
      return connection
    },
    listenedMethods: () => [...handlers.keys()],
    /** The server sends an event to a group, as the generic method and as its own type. */
    send(group: string, envelope: unknown) {
      if (!control.connected || !groups.has(group)) return
      const type = (envelope as { type?: unknown }).type
      for (const method of [String(type), 'IncidentEvent']) for (const handler of handlers.get(method) ?? []) handler(envelope)
    },
    /** The transport drops; SignalR starts its automatic reconnect. */
    drop(error = new Error('WebSocket closed with status code: 1006')) {
      control.connected = false
      groups.clear()
      for (const callback of reconnecting) callback(error)
    },
    /** Automatic reconnect succeeded, with a new connection id and no groups. */
    restore() {
      control.connected = true
      for (const callback of reconnected) callback('connection-2')
    },
    /** Automatic reconnect gave up. */
    close(error = new Error('Connection disconnected')) {
      control.connected = false
      groups.clear()
      for (const callback of closed) callback(error)
    },
  }
}
