import type { Location } from 'react-router'

export const DEFAULT_AFTER_LOGIN = '/overview'

/** State the guard passes to /login so the user returns to where they were. */
export interface LoginLocationState {
  from?: Pick<Location, 'pathname' | 'search' | 'hash'>
}

/**
 * Where to go after signing in. Only same-app paths are accepted, and never /login itself,
 * so a crafted state cannot send the user off-site or into a redirect loop.
 */
export function returnPath(state: unknown): string {
  const from = (state as LoginLocationState | null)?.from
  const pathname = from?.pathname
  if (typeof pathname !== 'string' || !pathname.startsWith('/') || pathname.startsWith('//')) {
    return DEFAULT_AFTER_LOGIN
  }
  // Never send a fresh sign-in back to a sign-in or sign-up screen.
  if (['/login', '/signup'].some((page) => pathname === page || pathname.startsWith(`${page}/`))) {
    return DEFAULT_AFTER_LOGIN
  }
  return `${pathname}${from?.search ?? ''}${from?.hash ?? ''}`
}
