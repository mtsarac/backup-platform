import { useLocation, useNavigate } from 'react-router-dom'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { QueryState } from '@/components/data/query-state'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { comparators, jobColumns, jobDetails, statusFacet, statusFilterKeys, statusFilters } from '@/features/backup-jobs/job-list'
import type { JobStatus } from '@/features/backup-jobs/job-status'
import { engineLabels } from '@/features/discovery/status'
import { compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { tx, useLanguage } from '@/lib/i18n'
import { useJobRows } from '@/pages/dashboard/use-protection'

const listConfig = {
  search: true,
  filters: { status: statusFilterKeys, engine: 'text' },
  sort: { first: { name: 'asc', last: 'desc', next: 'asc', created: 'desc' }, default: { key: 'created', dir: 'desc' } },
} as const

export function AgentJobs({ agentId }: { agentId: string }) {
  useLanguage()
  const navigate = useNavigate()
  const { tenantId } = useTenant()
  const { search: urlSearch } = useLocation()
  const state = useListState(listConfig)
  const data = useJobRows(tenantId)
  const base = `/tenants/${tenantId}`
  const { status, engine: engineFilter } = state.filters
  const scope = data.rows.filter(row => row.job.agentId === agentId)
  const engines = [...new Set(scope.map(row => row.job.configuration.engine))]
  const engine = engines.find(item => item === engineFilter)
  const list = useClientList(scope, state, {
    searchText: row => `${row.job.name} ${row.job.configuration.database}`,
    filters: {
      status: row => (statusFilters[status as keyof typeof statusFilters] as readonly JobStatus[]).includes(row.status),
      engine: row => !engine || row.job.configuration.engine === engine,
    },
    comparators, tieBreak: (a, b) => compareText(a.job.name, b.job.name) || compareText(a.job.id, b.job.id), pageSize: state.pageSize,
  })
  const facets: DataTableFacet[] = [
    statusFacet(scope, status, value => state.setFilter('status', value)),
    ...(engines.length > 1 ? [{ key: 'engine', label: tx('Veritabanı türü'), value: engine ?? '', onChange: (value: string) => state.setFilter('engine', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...engines.map(item => ({ value: item, label: engineLabels[item] ?? item, count: scope.filter(row => row.job.configuration.engine === item).length })),
    ] }] : []),
  ]
  return <QueryState isPending={data.isPending} error={data.error}>
    <DataTable
      rows={list.rows}
      columns={jobColumns({ base, listSearch: urlSearch, includeAgent: false })}
      keyExtractor={row => row.job.id}
      caption={tx('Bu bilgisayarın yedekleme işleri')}
      sort={sortProps(state)}
      filtering={state.filtering}
      emptyMessage={tx('Bu bilgisayar için tanımlı yedekleme işi yok.')}
      noResultsMessage={tx('Aramanızla eşleşen iş yok.')}
      onClearFilters={state.filtering ? state.clear : undefined}
      toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('Yedekleme işi ara'), placeholder: tx('Yedekleme işi adı') }, facets, onClear: state.clear }}
      pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Yedekleme işi sayfaları') }}
      details={jobDetails}
      rowActionsLabel={row => row.job.name}
      rowActions={row => <DropdownMenuItem onClick={() => navigate(`${base}/backup-jobs/${encodeURIComponent(row.job.id)}`)}>{tx('İşi aç')}</DropdownMenuItem>}
    />
  </QueryState>
}
