/** A random key for the Idempotency-Key header. crypto.randomUUID needs https or localhost, so it is not used. */
export function newIdempotencyKey(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (byte) => byte.toString(16).padStart(2, '0')).join('')
}
