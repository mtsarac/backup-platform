import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import { platformPaths } from '../paths'
import { useStorageUsage } from './hooks'
import { quotaStates, type StorageUsageRow } from '@/features/storage/types'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { formatBytes } from '@/lib/format'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const listConfig = {
  search: true,
  filters: { quotaState: quotaStates },
  sort: { first: { tenant: 'asc', used: 'desc', quota: 'desc', state: 'asc' }, default: { key: 'tenant', dir: 'asc' } },
  pageSize: 5,
  pageSizes: [5, 10, 25, 50],
  paramPrefix: 'storage-',
} as const

export function DashboardStorage() {
  useLanguage()
  const state = useListState(listConfig)
  const quotaState = state.filters.quotaState
  const query = useStorageUsage({ ...toServerQuery(state), quotaState: quotaState || undefined })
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
    options: Object.entries(quotaNames).map(([value, label]) => ({ value, label })),
  }
  return <Section title={tx('Depolama kullanımı')} description={tx('Kullanılan ve rezerve alan, etkin limit ve kota durumu.')} flush className="overflow-hidden"
    actions={<Link className={`${linkClass} text-sm`} to={platformPaths.storage}>{tx('Tüm depolama kullanımı')}</Link>}>
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={tx('Depolama kullanımı')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(row) => row.tenantId}
          toolbar={{
            search: { value: state.search, onChange: state.setSearch, label: tx('Çalışma alanı ara'), placeholder: tx('Çalışma alanı adı') },
            facets: [quotaFacet],
            onClear: state.filtering ? state.clear : undefined,
          }}
          isPending={query.isPending} isFetching={query.isFetching} error={query.error} onRetry={() => void query.refetch()}
          filtering={state.filtering}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : tx('Henüz depolama kullanım kaydı yok.')}
          onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: tx('Depolama kullanımı') }} />}
  </Section>
}
