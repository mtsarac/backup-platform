import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import { DataList, type Column } from '@/components/data/data-list'
import { Section } from '@/components/ui/section'
import type { QuotaState, StorageUsageRow } from '@/features/storage/types'
import { bareListClass } from '@/features/lists/list-empty'
import { platformPaths } from '../paths'
import { linkClass } from '@/components/ui/form-styles'
import { useStorageUsage } from './hooks'
import { allocatedPercent } from '@/features/storage/format'
import { formatBytes } from '@/lib/format'
import { StatusPill } from '@/components/data/status-pill'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const columns: Column<StorageUsageRow>[] = [
  { key: 'tenant', get header() { return tx("Tenant") }, wrap: true, render: (row) => <Link className={linkClass} to={platformPaths.tenant(row.tenantId)}>{row.tenantName}</Link> },
  { key: 'used', get header() { return tx("Kullanılan") }, render: (row) => row.usedBytes !== null ? formatBytes(row.usedBytes) : '—' },
  { key: 'limit', get header() { return tx("Limit") }, render: (row) => row.limitBytes !== null ? formatBytes(row.limitBytes) : '—' },
  { key: 'percent', get header() { return tx("Doluluk") }, render: (row) => { const percent = allocatedPercent(row.usedBytes ?? 0, row.reservedBytes ?? 0, row.limitBytes); return percent === null ? '—' : `%${percent}` } },
  { key: 'state', card: 'status', get header() { return tx("Kota durumu") }, render: (row) => row.state ? <StatusPill domain="quota" status={row.state} /> : '—' },
]

const bounded = (quotaState: QuotaState) => ({ page: 1, pageSize: 5, quotaState, sort: 'used', dir: 'desc' }) as const

/** Every tenant at or above its warning threshold, most urgent first: over the limit, then critical, then warning. A bounded preview of the server filter, never a total built from one page. */
export function DashboardQuotaAttention() {
  useLanguage()
  const over = useStorageUsage(bounded('OverQuota'))
  const critical = useStorageUsage(bounded('Critical'))
  const warning = useStorageUsage(bounded('Warning'))
  const queries = [over, critical, warning]
  const rows = queries.flatMap((query) => query.data?.items ?? [])
  const pending = queries.some((query) => query.isPending)
  const error = queries.find((query) => query.error)?.error ?? null
  return <Section title={tx("Limite yakın ve limiti aşan tenantlar")}
    description={pending ? undefined : tx("{0} tenant limiti aştı, {1} kritik, {2} uyarı düzeyinde.", { "0": over.data?.totalCount ?? 0, "1": critical.data?.totalCount ?? 0, "2": warning.data?.totalCount ?? 0 })}
    flush className="overflow-hidden"
    actions={<Link className={`${linkClass} text-sm`} to={platformPaths.storage}>{tx("Tüm depolama kullanımı")}</Link>}>
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={pending} error={error}>
      <DataList className={bareListClass} rows={rows} columns={columns} keyExtractor={(row) => row.tenantId} emptyMessage={tx("Limite yaklaşan veya limiti aşan tenant yok.")} />
    </QueryState>
  </Section>
}
