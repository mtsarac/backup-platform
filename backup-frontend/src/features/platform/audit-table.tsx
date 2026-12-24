import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import type { Column, SortState } from '@/components/data/data-list'
import { DataTable, type DataTableFullToolbar, type DataTablePagination } from '@/components/data/data-table'
import { RelativeTime } from '@/components/data/relative-time'
import { Badge } from '@/components/ui/badge'
import { platformPaths } from './paths'
import { linkClass } from '@/components/ui/form-styles'
import type { PlatformAuditEntry } from './types'
import { formatDateTime } from '@/lib/format'
import { auditActionLabel } from '@/features/audit/action-labels'
import { auditDetailItems, supportRequestSummary } from '@/features/audit/audit-details'

const actorLabels: Record<PlatformAuditEntry['actorKind'], string> = {
  get PlatformAdmin() { return tx("Platform yöneticisi") },
  get UserAdmin() { return tx("UserAdmin") },
  get System() { return tx("Sistem") },
  get User() { return tx("Kullanıcı") },
  get Anonymous() { return tx("Anonim") },
}

type AuditTableProps = {
  rows: readonly PlatformAuditEntry[]
  emptyMessage: string
  showTenant?: boolean
  className?: string
  isPending?: boolean
  error?: unknown
  onRetry?: () => void
  onClearFilters?: () => void
} & (
  | { toolbar: DataTableFullToolbar | undefined; sort: SortState | undefined; pagination: DataTablePagination | undefined; exception?: 'activity-feed' }
  | { exception: 'activity-feed'; toolbar?: never; sort?: never; pagination?: never }
)

export function AuditTable({ rows, emptyMessage, showTenant = true, className, sort, toolbar, pagination, exception, isPending, error, onRetry, onClearFilters }: AuditTableProps) {
  useLanguage()
  const columns: Column<PlatformAuditEntry>[] = [
    { key: 'at', header: tx('Zaman'), sortable: true, render: (entry) => <RelativeTime value={entry.at} /> },
    { key: 'action', card: 'title', header: tx('İşlem'), sortable: true, wrap: true, render: (entry) => { const summary = entry.action === 'tenant.support_request' ? supportRequestSummary(entry.targetId, entry.details) : ''; return <span className="font-medium">{auditActionLabel(entry.action) ?? tx('Bilinmeyen işlem')}{summary ? <span className="block font-normal text-muted-foreground">{summary}</span> : null}</span> } },
    { key: 'actor', header: tx('Yapan'), sortable: true, wrap: true, render: (entry) => <div className="flex flex-wrap items-center gap-1.5"><span>{entry.actorDisplayName ?? tx('Bilinmeyen kullanıcı')}</span><Badge tone={entry.actorKind === 'System' || entry.actorKind === 'Anonymous' ? 'neutral' : 'accent'}>{actorLabels[entry.actorKind]}</Badge></div> },
    ...(showTenant ? [{ key: 'tenant', header: tx('Tenant'), sortable: true, wrap: true, render: (entry: PlatformAuditEntry) => entry.tenantId ? <Link className={`${linkClass} inline-flex items-center`} to={platformPaths.tenant(entry.tenantId)}>{entry.tenantName ?? tx('Tenant')}</Link> : <span className="text-muted-foreground">-</span> }] : []),
  ]
  return <DataTable caption={tx('Denetim kayıtları')} rows={rows} columns={columns} keyExtractor={(entry) => entry.id} emptyMessage={emptyMessage} className={className} sort={sort}
    toolbar={toolbar} pagination={pagination} exception={exception} isPending={isPending} error={error} onRetry={onRetry} onClearFilters={onClearFilters} rowActionsLabel={(entry) => auditActionLabel(entry.action) ?? tx('Bilinmeyen işlem')}
    details={(entry) => [
      { label: tx('İşlem kodu'), value: entry.action },
      { label: tx('Hedef türü'), value: entry.targetType },
      { label: tx('Hedef kimliği'), value: entry.targetId },
      { label: tx('Kayıt kimliği'), value: entry.id },
      { label: tx('Yapan kimliği'), value: entry.actorUserId },
      { label: tx('Yapan türü'), value: entry.actorKind },
      { label: tx('Tam zaman'), value: formatDateTime(entry.at) },
      ...auditDetailItems(entry.details),
    ]} />
}
