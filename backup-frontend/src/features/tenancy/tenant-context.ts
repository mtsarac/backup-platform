import { createContext } from 'react'
import type { TenantMembership } from '@/features/auth/types'

export interface TenantContextValue { tenantId: string; tenant: TenantMembership }
export const TenantContext = createContext<TenantContextValue | null>(null)
