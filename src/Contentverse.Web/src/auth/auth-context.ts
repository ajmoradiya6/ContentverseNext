import { createContext, useContext } from 'react'
import type { User } from 'oidc-client-ts'

export interface AuthContextValue {
  enabled: boolean
  loading: boolean
  user: User | null
  accessToken?: string
  error?: string
  signedOut: boolean
  signIn: (returnUrl?: string) => Promise<void>
  signOut: () => Promise<void>
}

export const AuthContext = createContext<AuthContextValue | null>(null)

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext)
  if (!value) throw new Error('useAuth must be used inside AuthProvider.')
  return value
}
