import type { ReactNode } from 'react'
import { Navigate, Outlet, useLocation } from 'react-router'
import { useAuth } from './auth-context'
import type { LoginLocationState } from './return-path'
import { canApprove } from './roles'

const CHANGE_PASSWORD_PATH = '/account/password'

/** Route element: renders child routes only with a session, else redirects to /login. */
export function RequireAuth() {
  const { session } = useAuth()
  const location = useLocation()
  if (!session) {
    const state: LoginLocationState = {
      from: { pathname: location.pathname, search: location.search, hash: location.hash },
    }
    return <Navigate to="/login" replace state={state} />
  }
  // The API answers 403 to everything else until a temporary password is replaced.
  if (session.user.mustChangePassword && location.pathname !== CHANGE_PASSWORD_PATH) {
    return <Navigate to={CHANGE_PASSWORD_PATH} replace />
  }
  return <Outlet />
}

/**
 * Renders approve, reject and rollback controls for Approvers only (UI-T21). Viewers get the
 * fallback; the controls are not rendered at all, not merely disabled. The server still checks
 * the role on every write.
 */
export function ApproverOnly({ children, fallback = null }: { children: ReactNode; fallback?: ReactNode }) {
  const { user } = useAuth()
  return <>{canApprove(user?.role) ? children : fallback}</>
}
