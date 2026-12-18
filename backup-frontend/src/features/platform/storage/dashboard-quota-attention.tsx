import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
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
import { StatusBadge } from '@/components/ui/status-badge'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { Button } from '@/components/ui/button'

const columns: Column<StorageUsageRow>[] = [
  { key: 'tenant', get header() { return tx("Çalışma alanı") }, wrap: true, render: (row) => <Link className={linkClass} to={platformPaths.tenant(row.tenantId)}>{row.tenantName}</Link> },
  { key: 'used', get header() { return tx("Kullanılan") }, render: (row) => row.usedBytes !== null ? formatBytes(row.usedBytes) : '-' },
  { key: 'limit', get header() { return tx("Limit") }, render: (row) => row.limitBytes !== null ? formatBytes(row.limitBytes) : '-' },
  { key: 'percent', get header() { return tx("Doluluk") }, render: (row) => { const percent = allocatedPercent(row.usedBytes ?? 0, row.reservedBytes ?? 0, row.limitBytes); return percent === null ? '-' : `%${percent}` } },
  { key: 'state', card: 'status', get header() { return tx("Kota durumu") }, render: (row) => row.state ? <StatusBadge domain="quota" status={row.state} /> : '-' },
]

const bounded = (quotaState: QuotaState, page: number) => ({ page, pageSize: 5, quotaState, sort: 'used', dir: 'desc' }) as const

export function DashboardQuotaAttention() {
  useLanguage()
  const [page, setPage] = useState(1)
  const over = useStorageUsage(bounded('OverQuota', page))
  const critical = useStorageUsage(bounded('Critical', page))
  const warning = useStorageUsage(bounded('Warning', page))
  const queries = [over, critical, warning]
  const rows = queries.flatMap((query) => query.data?.items ?? [])
  const pending = queries.some((query) => query.isPending)
  const error = queries.find((query) => query.error)?.error ?? null
  const total = queries.reduce((sum, query) => sum + (query.data?.totalCount ?? 0), 0)
  const lastPage = Math.max(1, Math.ceil(Math.max(...queries.map((query) => query.data?.totalCount ?? 0)) / 5))
  const fetching = queries.some((query) => query.isFetching)
  useEffect(() => { if (!fetching && page > lastPage) setPage(lastPage) }, [fetching, page, lastPage])
  return <Section title={tx("Limite yakın ve limiti aşan çalışma alanları")}
    description={pending ? undefined : tx("{0} çalışma alanı limiti aştı, {1} kritik, {2} uyarı düzeyinde.", { "0": over.data?.totalCount ?? 0, "1": critical.data?.totalCount ?? 0, "2": warning.data?.totalCount ?? 0 })}
    flush className="overflow-hidden"
    actions={<Link className={`${linkClass} text-sm`} to={platformPaths.storage}>{tx("Tüm kota durumları")}</Link>}>
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={pending} error={error}>
      <DataList className={bareListClass} rows={rows} columns={columns} keyExtractor={(row) => row.tenantId} emptyMessage={tx("Limite yaklaşan veya limiti aşan çalışma alanı yok.")} />
      {total > 0 && <nav aria-label={tx("Kota durumu sayfaları")} className="flex flex-wrap items-center justify-between gap-3 p-4 text-sm">
        <span className="text-muted-foreground">{tx("{0} kayıt · Sayfa {1} / {2}", { '0': total, '1': page, '2': lastPage })}</span>
        {lastPage > 1 && <div className="flex gap-2">
          <Button variant="outline" disabled={fetching || page <= 1} onClick={() => setPage(page - 1)}>{tx("Önceki")}</Button>
          <Button variant="outline" disabled={fetching || page >= lastPage} onClick={() => setPage(page + 1)}>{tx("Sonraki")}</Button>
        </div>}
      </nav>}
    </QueryState>
  </Section>
}
