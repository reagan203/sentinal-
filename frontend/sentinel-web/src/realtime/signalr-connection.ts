import { HubConnectionBuilder, LogLevel, type ILogger } from '@microsoft/signalr'
import { redactTokens } from './redact-tokens'

/** SignalR's own log lines, warnings and up only, with tokens removed. */
const redactingLogger: ILogger = {
  log(level, message) {
    if (level >= LogLevel.Warning) console.warn('[SignalR]', redactTokens(message))
  },
}

/**
 * The real hub connection. Loaded on demand (SignalRIncidentStream.start), because the SignalR client
 * is large and no screen needs it to show its first data.
 */
export function createHubConnection(hubUrl: string, accessTokenFactory: () => Promise<string>, delays: readonly number[]) {
  return new HubConnectionBuilder()
    .withUrl(hubUrl, { accessTokenFactory })
    .withAutomaticReconnect([...delays])
    .configureLogging(redactingLogger)
    .build()
}
