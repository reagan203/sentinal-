/**
 * How often screens read the API again, in one place. Live events arrive over SignalR; polling covers
 * what the hub does not push and the time without a connection.
 */
export const REFRESH_MS = {
  /** A decision was just recorded and the worker is acting on it. */
  decision: 3_000,
  /** A deployment, rollback or recovery check is under way. */
  moving: 5_000,
  /** Nothing is moving, but the screen shows data that no event announces. */
  idle: 15_000,
  /** There is no live stream. */
  fallback: 30_000,
} as const

/** How long data counts as fresh: opening a screen again within this time does not read it again. */
export const STALE_AFTER_MS = 30_000
