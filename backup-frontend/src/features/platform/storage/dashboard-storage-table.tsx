import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import type { StorageUsageRow } from '@/features/storage/types'
import { quotaStates } from '@/features/storage/types'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { formatBytes } from '@/lib/format'
import { platformPaths } from '../paths'
import { useStorageUsage } from './hooks'

const attentionStates = ['OverQuota', 'Critical', 'Warning'] as const
const sort = { first: { tenant: 'asc', used: 'desc', quota: 'desc', state: 'asc' }, default: { key: 'tenant', dir: 'asc' } } as const

function storageListConfig(attention: boolean) {
  return {
    search: true,
    filters: { quotaState: attention ? attentionStates : quotaStates },
    sort,
    pageSize: 3,
    pageSizes: [3, 5, 10, 25],
    paramPrefix: attention ? 'attention-' : 'storage-',
  } as const
}

export function DashboardStorageTable({ attention = false }: { attention?: boolean }) {
  useLanguage()
  const state = useListState(storageListConfig(attention))
  const quotaState = state.filters.quotaState
  const query = useStorageUsage({ ...toServerQuery(state), ...(attention ? { needsAttention: true } : {}), quotaState: quotaState || undefined })
  const data = query.data
  const quotaNames: Record<string, string> = { all: tx('Tümü'), Normal: tx('Yeterli alan var'), Warning: tx('Alan azalıyor'), Critical: tx('Alan dolmak üzere'), OverQuota: tx('Kota doldu'), Unlimited: tx('Limitsiz') }
  const columns: Column<StorageUsageRow>[] = [
    { key: 'tenant', sortable: true, wrap: true, header: tx('Çalışma alanı'), render: (row) => <Link className={linkClass} to={platformPaths.tenant(row.tenantId)}>{row.tenantName}</Link> },
    { key: 'used', sortable: true, numeric: true, header: tx('Kullanılan'), render: (row) => row.hasUsage && row.usedBytes !== null ? formatBytes(row.usedBytes) : tx('Henüz hesaplanmadı') },
    { key: 'quota', sortable: true, numeric: true, header: tx('Limit'), render: (row) => row.limitBytes === null ? (row.unlimited ? tx('Limitsiz') : tx('Limit tanımlı değil')) : formatBytes(row.limitBytes) },
    { key: 'state', sortable: true, card: 'status', header: tx('Kota durumu'), render: (row) => row.state ? <StatusBadge domain="quota" status={row.state} /> : <StatusBadge variant="neutral">{tx('Henüz hesaplanmadı')}</StatusBadge> },
  ]
  const quotaFacet: DataTableFacet = {
    key: 'quotaState', label: tx('Kota durumu'), value: quotaState || 'all',
    onChange: value => state.setFilter('quotaState', value === 'all' ? '' : value),
    options: Object.entries(quotaNames).filter(([value]) => !attention || value === 'all' || (attentionStates as readonly string[]).includes(value)).map(([value, label]) => ({ value, label })),
  }
  return <Section title={attention ? tx('Limite yakın ve limiti aşan çalışma alanları') : tx('Depolama kullanımı')} flush
    actions={<Link className={`${linkClass} text-sm`} to={platformPaths.storage}>{attention ? tx('Tüm kota durumları') : tx('Tüm depolama kullanımı')}</Link>}>
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={attention ? tx('Kota durumu') : tx('Depolama kullanımı')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(row) => row.tenantId}
          toolbar={{
            search: { value: state.search, onChange: state.setSearch, label: tx('Çalışma alanı ara'), placeholder: tx('Çalışma alanı adı') },
            facets: [quotaFacet],
            onClear: state.filtering ? state.clear : undefined,
          }}
          isPending={query.isPending} isFetching={query.isFetching} error={query.error} onRetry={() => void query.refetch()}
          filtering={state.filtering}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : attention ? tx('Limite yaklaşan veya limiti aşan çalışma alanı yok.') : tx('Henüz depolama kullanım kaydı yok.')}
          onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: attention ? tx('Kota durumu sayfaları') : tx('Depolama kullanımı') }} />}
  </Section>
}
