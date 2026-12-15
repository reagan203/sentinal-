import {
  useCallback,
  useEffect,
  useMemo,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { ApiError, setTokenProvider } from '@/api/http'
import { AuthContext, type AuthContextValue } from './auth-context'
import { msUntilExpiry, sessionStore, type Session } from './session-store'

// setTimeout overflows above 2^31-1 ms (about 24.8 days); re-arm in steps beyond that.
const MAX_TIMER_MS = 2_147_483_647

function isUnauthorized(error: unknown): boolean {
  return error instanceof ApiError && error.isUnauthorized
}

/**
 * Owns the client-side session: supplies the token to the HTTP client, ends the session when
 * the JWT expires or the server answers 401, and drops cached data on every session change.
 * Must sit inside QueryProvider.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient()

  // Registered during the first render, before any child query can fire.
  useState(() => {
    setTokenProvider({ getToken: sessionStore.getToken })
    return true
  })

  const session = useSyncExternalStore(sessionStore.subscribe, sessionStore.getSession)
  const endReason = useSyncExternalStore(sessionStore.subscribe, sessionStore.getEndReason)

  // Cached responses belong to the user who fetched them.
  useEffect(() => {
    return sessionStore.subscribe(() => {
      if (!sessionStore.getSession()) {
        queryClient.cancelQueries()
        queryClient.clear()
      }
    })
  }, [queryClient])

  // Session expiry: end it when the JWT's expiresAt passes.
  useEffect(() => {
    if (!session) return
    let timer: ReturnType<typeof setTimeout>
    const arm = () => {
      const remaining = msUntilExpiry(session)
      if (remaining <= 0) {
        sessionStore.end('expired')
        return
      }
      timer = setTimeout(arm, Math.min(remaining, MAX_TIMER_MS))
    }
    arm()
    return () => clearTimeout(timer)
  }, [session])

  // A 401 on any request made with a session means the server no longer accepts the token
  // (expired, key rotated, user removed). The login request itself has no session, so a wrong
  // password never lands here.
  useEffect(() => {
    const onError = (error: unknown) => {
      if (sessionStore.getSession() && isUnauthorized(error)) {
        sessionStore.end('expired')
      }
    }
    const offQueries = queryClient.getQueryCache().subscribe((event) => {
      if (event.type === 'updated' && event.action.type === 'error') onError(event.action.error)
    })
    const offMutations = queryClient.getMutationCache().subscribe((event) => {
      if (event.type === 'updated' && event.action.type === 'error') onError(event.action.error)
    })
    return () => {
      offQueries()
      offMutations()
    }
  }, [queryClient])

  const signIn = useCallback((next: Session) => {
    queryClient.clear()
    sessionStore.start(next)
  }, [queryClient])

  const signOut = useCallback(() => {
    sessionStore.end('signed-out')
  }, [])

  const value = useMemo<AuthContextValue>(
    () => ({ session, user: session?.user ?? null, endReason, signIn, signOut }),
    [session, endReason, signIn, signOut],
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}
