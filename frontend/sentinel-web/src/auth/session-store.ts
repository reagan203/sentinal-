import { LoginResponse } from '@/api/generated/model/loginResponse.zod'
import type { User } from '@/api/generated/model/user.zod'

/**
 * The signed-in session, exactly as POST /auth/login returns it (docs/components/auth.md):
 * an 8 h HS256 JWT, its expiry and the user. There is no refresh token; when the token
 * expires the user signs in again.
 */
export interface Session {
  accessToken: string
  expiresAt: string
  user: User
}

/** Why the last session ended; the login page explains it. */
export type SessionEndReason = 'signed-out' | 'expired'

/**
 * Storage: sessionStorage, scoped to this tab and cleared when it closes.
 * The docs give no storage rule, so this is the narrowest option that still keeps the
 * session across a page refresh (E2E-04 refreshes mid-incident). localStorage would keep
 * the token after the browser closes and share it across tabs; memory alone would sign the
 * user out on every refresh. The token is never logged or put in a URL by this module.
 */
export const SESSION_STORAGE_KEY = 'sentinel.session'

type Listener = () => void

function storage(): Storage | undefined {
  try {
    return typeof window === 'undefined' ? undefined : window.sessionStorage
  } catch {
    // Storage can be blocked by browser privacy settings; fall back to memory only.
    return undefined
  }
}

function expiryMs(session: Session): number {
  return Date.parse(session.expiresAt)
}

export function isExpired(session: Session, now: number = Date.now()): boolean {
  const expires = expiryMs(session)
  return Number.isNaN(expires) || expires <= now
}

function readStored(): Session | null {
  const raw = storage()?.getItem(SESSION_STORAGE_KEY)
  if (!raw) return null
  try {
    const parsed = LoginResponse.safeParse(JSON.parse(raw))
    if (parsed.success && !isExpired(parsed.data)) {
      return parsed.data
    }
  } catch {
    // Corrupt entry: treated as signed out below.
  }
  storage()?.removeItem(SESSION_STORAGE_KEY)
  return null
}

/**
 * A small external store (read with useSyncExternalStore) so the HTTP token provider, the
 * React tree and tests all see one session.
 */
class SessionStore {
  #session: Session | null = readStored()
  #endReason: SessionEndReason | null = null
  #listeners = new Set<Listener>()

  getSession = (): Session | null => this.#session

  getEndReason = (): SessionEndReason | null => this.#endReason

  subscribe = (listener: Listener): (() => void) => {
    this.#listeners.add(listener)
    return () => {
      this.#listeners.delete(listener)
    }
  }

  /** The bearer token for the HTTP client, or null when absent or expired. */
  getToken = (): string | null => {
    const session = this.#session
    if (!session) return null
    if (isExpired(session)) {
      this.end('expired')
      return null
    }
    return session.accessToken
  }

  start(session: Session): void {
    this.#session = session
    this.#endReason = null
    storage()?.setItem(SESSION_STORAGE_KEY, JSON.stringify(session))
    this.#emit()
  }

  end(reason: SessionEndReason): void {
    if (!this.#session) return
    this.#session = null
    this.#endReason = reason
    storage()?.removeItem(SESSION_STORAGE_KEY)
    this.#emit()
  }

  /** Re-reads storage; for tests that seed sessionStorage before rendering. */
  reload(): void {
    this.#session = readStored()
    this.#endReason = null
    this.#emit()
  }

  #emit(): void {
    for (const listener of this.#listeners) listener()
  }
}

export const sessionStore = new SessionStore()

export function msUntilExpiry(session: Session, now: number = Date.now()): number {
  return Math.max(0, expiryMs(session) - now)
}
