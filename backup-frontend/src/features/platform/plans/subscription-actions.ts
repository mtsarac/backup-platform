import type { Subscription } from './types'

export type SubscriptionAction = 'assign' | 'change' | 'suspend' | 'resume' | 'override' | 'remove'

export interface SubscriptionActions {
  primary: SubscriptionAction
  others: SubscriptionAction[]
}

export function subscriptionActions(subscription: Subscription | null): SubscriptionActions {
  switch (subscription?.status) {
    case 'Active': return { primary: 'change', others: ['suspend', 'override', 'remove'] }
    case 'Suspended': return { primary: 'resume', others: ['change', 'override', 'remove'] }
    default: return { primary: 'assign', others: [] }
  }
}
