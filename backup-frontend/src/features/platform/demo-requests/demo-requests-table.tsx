import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { compareDate, compareText } from '@/features/lists/compare'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { tx, useLanguage } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'
import type { DemoRequest } from './types'

const listConfig = {
  search: true,
  sort: { first: { name: 'asc', company: 'asc', email: 'asc', createdAt: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

const comparators = {
  name: (a: DemoRequest, b: DemoRequest) => compareText(a.name, b.name),
  company: (a: DemoRequest, b: DemoRequest) => compareText(a.company, b.company),
  email: (a: DemoRequest, b: DemoRequest) => compareText(a.email, b.email),
  createdAt: (a: DemoRequest, b: DemoRequest) => compareDate(a.createdAt, b.createdAt),
}

export function DemoRequestsTable({ rows, isPending, error, onRetry }: { rows: readonly DemoRequest[]; isPending: boolean; error: unknown; onRetry: () => void }) {
  useLanguage()
  const state = useListState(listConfig)
  const list = useClientList(rows, state, {
    searchText: (row) => `${row.name} ${row.company} ${row.email} ${row.message}`,
    comparators,
    tieBreak: (a, b) => compareText(a.id, b.id),
    pageSize: state.pageSize,
  })
  const columns: Column<DemoRequest>[] = [
    { key: 'name', card: 'title', header: tx('Ad'), sortable: true, wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
    { key: 'company', header: tx('Şirket'), sortable: true, wrap: true, render: (row) => row.company },
    { key: 'email', header: tx('E-posta'), sortable: true, wrap: true, render: (row) => <a className="underline underline-offset-2" href={`mailto:${row.email}`}>{row.email}</a> },
    { key: 'message', header: tx('Mesaj'), wrap: true, render: (row) => row.message },
    { key: 'createdAt', header: tx('Talep zamanı'), sortable: true, render: (row) => formatDateTime(row.createdAt) },
  ]
  const empty = !isPending && !error && rows.length === 0
  return <div className="space-y-4">
    {!empty && <ListToolbar state={state} label={tx('Demo talebi filtreleri')} total={list.total} search={{ label: tx('Ara'), placeholder: tx('Ad, şirket, e-posta veya mesaj') }} />}
    <DataTable
      rows={list.rows}
      columns={columns}
      keyExtractor={(row) => row.id}
      caption={tx('Demo talepleri')}
      sort={sortProps(state)}
      isPending={isPending}
      error={error}
      onRetry={onRetry}
      emptyMessage={empty ? tx('Henüz demo talebi yok.') : tx('Filtrelere uygun demo talebi bulunamadı.')}
      onClearFilters={state.filtering ? state.clear : undefined}
      pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage }}
    />
  </div>
}
