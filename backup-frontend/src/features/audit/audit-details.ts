import { tx } from '@/lib/i18n'
import type { TechnicalItem } from '@/components/ui/technical-details'
import type { AuditDetailValue } from '@/features/platform/types'

function detailValue(value: AuditDetailValue) {
  if (value === null) return '-'
  if (typeof value === 'boolean') return value ? tx('Evet') : tx('Hayır')
  return String(value)
}

export function auditDetailItems(details: Record<string, AuditDetailValue> | null | undefined): TechnicalItem[] {
  return Object.entries(details ?? {}).map(([label, value]) => ({ label, value: detailValue(value) }))
}

export function supportRequestSummary(targetId: string, details: Record<string, AuditDetailValue> | null | undefined): string {
  const method = typeof details?.method === 'string' ? details.method : ''
  const path = targetId.split('/').filter((part) => part && part !== 'api' && part !== 'tenants' && !part.startsWith('{')).join('/')
  return [method, path].filter(Boolean).join(' ')
}

export function auditResultLabel(result: string | null | undefined): string {
  if (result === 'Success') return tx('Tamamlandı')
  if (result === 'Failed' || result === 'Failure') return tx('Başarısız')
  return tx('Sonuç teknik ayrıntılarda')
}
