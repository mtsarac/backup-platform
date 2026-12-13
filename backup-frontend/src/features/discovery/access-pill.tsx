import { tx, useLanguage } from '@/lib/i18n'
import { StatusBadge } from '@/components/ui/status-badge'
import { TLS_UNAVAILABLE } from './status'
import type { DiscoveryInstanceSummary } from './types'

export function AccessPill({ status, reasonCode }: { status: DiscoveryInstanceSummary['access']; reasonCode: string | null }) {
  useLanguage()
  return reasonCode === TLS_UNAVAILABLE ? <StatusBadge level="urgent">{tx("Şifreli bağlantı yok")}</StatusBadge> : <StatusBadge domain="access" status={status} />
}
