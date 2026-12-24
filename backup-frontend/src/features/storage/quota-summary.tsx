import { useLanguage } from '@/lib/i18n'
import { StatusBadge } from '@/components/ui/status-badge'
import type { TenantQuota } from './types'

export function StandingBadge({ quota }: { quota: Pick<TenantQuota, 'state' | 'subscriptionStatus'> }) {
  useLanguage()
  return quota.subscriptionStatus === 'NoSubscription' ? <StatusBadge domain="subscription" status="NoSubscription" /> : <StatusBadge domain="quota" status={quota.state} />
}
