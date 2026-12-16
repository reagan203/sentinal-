/** Removes access tokens from anything that may be logged: SignalR puts them in WebSocket URLs. */
export function redactTokens(text: string): string {
  return text
    .replace(/(access_token=)[^&\s"']+/gi, '$1[redacted]')
    .replace(/(Bearer\s+)[A-Za-z0-9._~+/=-]+/g, '$1[redacted]')
}
