import { tx } from '@/lib/i18n'
import type { InAppNotification } from './types'
import { shareEventTypes } from './labels'

export function notificationTarget(item: InAppNotification, role?: string, currentTenantId?: string): { href: string; label: string } | null {
  const tenantId = item.tenantId || currentTenantId
  const platform = role === 'PlatformAdmin'
  const tenant = tenantId ? encodeURIComponent(tenantId) : null
  if (item.type === 'security_suspicious_login') return { href: tenant ? `/tenants/${tenant}/settings/sessions` : '/account/sessions', label: tx('Oturumlara git') }
  if (item.type.startsWith('security_')) return { href: tenant ? `/tenants/${tenant}/settings/security` : '/account/security', label: tx('Güvenlik ayarlarına git') }
  if (shareEventTypes[item.type] === true || item.subjectKind === 'backup_share') return { href: platform ? '/platform/shares' : tenant ? `/tenants/${tenant}/backup-shares` : '/platform/shares', label: tx('Paylaşımlara git') }
  if (item.type === 'demo_request_created') return platform ? { href: '/platform/demo-requests', label: tx('Demo taleplerine git') } : null
  if (item.type === 'test' || item.type === 'recipient_verification' || item.subjectKind === 'channel') return { href: platform ? '/platform/notification-transports' : tenant ? `/tenants/${tenant}/settings` : '/platform/notification-transports', label: tx('Bildirim ayarlarına git') }
  if (item.type === 'quota_critical' || item.subjectKind === 'quota') return { href: platform ? (tenant ? `/platform/tenants/${tenant}` : '/platform') : tenant ? `/tenants/${tenant}` : '/', label: tx('Kotaya git') }
  if (item.type === 'backup_deletion_warning' || item.subjectKind === 'tenant') return tenant ? { href: `/tenants/${tenant}/backup-runs`, label: tx('Yedeklere git') } : null
  if (item.subjectKind === 'agent' && item.subjectId && tenant) return { href: platform ? `/platform/tenants/${tenant}/agents/${encodeURIComponent(item.subjectId)}` : `/tenants/${tenant}/agents/${encodeURIComponent(item.subjectId)}`, label: tx('Bilgisayara git') }
  if (item.subjectId && tenant && (item.subjectKind === 'backup_job' || ['backup_failed', 'backup_stale', 'backup_size_anomaly', 'replica_degraded'].includes(item.type))) return { href: `/tenants/${tenant}/backup-jobs/${encodeURIComponent(item.subjectId)}`, label: tx('Yedek işine git') }
  if (item.subjectKind === 'storage_connection' && item.subjectId && !platform && tenant) return { href: `/tenants/${tenant}/storage/connections/${encodeURIComponent(item.subjectId)}`, label: tx('Depolama bağlantısına git') }
  if (item.subjectKind === 'storage_connection' && platform) return { href: '/platform/storage/connections', label: tx('Depolama bağlantısına git') }
  if (tenant && !platform) {
    if (item.type === 'agent_offline') return { href: `/tenants/${tenant}/agents`, label: tx('Bilgisayarlara git') }
    if (item.type.startsWith('backup_')) return { href: `/tenants/${tenant}/backup-jobs`, label: tx('Yedek işlerine git') }
    return { href: `/tenants/${tenant}`, label: tx('Panele git') }
  }
  return null
}
