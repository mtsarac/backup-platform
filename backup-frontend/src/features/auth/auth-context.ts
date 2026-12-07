import { createContext } from 'react'
import type { LoginChallengeResult, TenantMembership, UserProfile } from './types'

export interface AuthContextValue {
  user: UserProfile | null
  tenants: TenantMembership[]
  isAuthenticated: boolean
  isLoading: boolean
  error: unknown
  sessionExpired: boolean
  loggedOut?: boolean
  login: (identifier: string, password: string, rememberMe: boolean) => Promise<LoginChallengeResult | void>
  completeSecondFactor: () => Promise<void>
  establishSession?: () => Promise<void>
  loginWithPasskey?: (rememberMe: boolean, identifier?: string) => Promise<void>
  verifySecondFactor?: () => Promise<void>
  logout: () => Promise<void>
  clearAuth: () => Promise<void>
  refresh: () => void
}
export const AuthContext = createContext<AuthContextValue | null>(null)
