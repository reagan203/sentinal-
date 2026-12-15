import { createContext, useContext } from 'react'
import type { User } from '@/api/generated/model/user.zod'
import type { Session, SessionEndReason } from './session-store'

export interface AuthContextValue {
  session: Session | null
  user: User | null
  endReason: SessionEndReason | null
  signIn(session: Session): void
  signOut(): void
}

export const AuthContext = createContext<AuthContextValue | null>(null)

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext)
  if (!value) {
    throw new Error('useAuth() must be used inside <AuthProvider>.')
  }
  return value
}
