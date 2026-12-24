import { AccessDenied } from '@/components/auth/access-denied'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'
import { useDemoRequests } from './hooks'
import type { DemoRequest } from './types'

const listConfig = {
  search: true,
  sort: { first: { name: 'asc', company: 'asc', email: 'asc', createdAt: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

export function DemoRequestsTable() {
  useLanguage()
  const state = useListState(listConfig)
  const query = useDemoRequests(toServerQuery(state))
  const data = query.data
  const columns: Column<DemoRequest>[] = [
    { key: 'name', card: 'title', header: tx('Ad'), sortable: true, wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
    { key: 'company', header: tx('Şirket'), sortable: true, wrap: true, render: (row) => row.company },
    { key: 'email', header: tx('E-posta'), sortable: true, wrap: true, render: (row) => <a className="underline underline-offset-2" href={`mailto:${row.email}`}>{row.email}</a> },
    { key: 'message', header: tx('Mesaj'), wrap: true, render: (row) => row.message },
    { key: 'createdAt', header: tx('Talep zamanı'), sortable: true, render: (row) => formatDateTime(row.createdAt) },
  ]
  if (isForbidden(query.error)) return <AccessDenied what={platformOnlyMessage()} />
  const empty = data !== undefined && data.totalCount === 0 && !state.filtering
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Ara'), placeholder: tx('Ad, şirket, e-posta veya mesaj') },
    onClear: state.filtering ? state.clear : undefined,
  }
  return <div className="space-y-4">
    <DataTable exception="backend-search-only"
      rows={data?.items ?? []}
      columns={columns}
      keyExtractor={(row) => row.id}
      caption={tx('Demo talepleri')}
      toolbar={!empty ? toolbar : undefined}
      sort={sortProps(state)}
      isPending={query.isPending}
      error={query.error}
      onRetry={() => void query.refetch()}
      emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : empty ? tx('Henüz demo talebi yok.') : tx('Filtrelere uygun demo talebi bulunamadı.')}
      onClearFilters={state.filtering ? state.clear : undefined}
      pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching }}
    />
  </div>
}
