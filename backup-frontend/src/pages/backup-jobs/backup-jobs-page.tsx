import { Link, useLocation, useNavigate } from 'react-router-dom'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { QueryState } from '@/components/data/query-state'
import { buttonVariants } from '@/components/ui/button-variants'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import type { JobStatus } from '@/features/backup-jobs/job-status'
import { comparators, jobColumns, jobDetails, statusFacet, statusFilterKeys, statusFilters } from '@/features/backup-jobs/job-list'
import { engineLabels } from '@/features/discovery/status'
import { compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { useJobRows } from '@/pages/dashboard/use-protection'

const listConfig = {
  search: true,
  filters: { status: statusFilterKeys, agent: 'text', engine: 'text', revoked: ['true'] },
  sort: { first: { name: 'asc', agent: 'asc', last: 'desc', next: 'asc', created: 'desc' }, default: { key: 'created', dir: 'desc' } },
} as const

export function BackupJobList({ agentId }: { agentId?: string }) {
  useLanguage()
  const large = useLargeScreen()
  const navigate = useNavigate()
  const { tenantId } = useTenant()
  const { search: urlSearch } = useLocation()
  const state = useListState(listConfig)
  const data = useJobRows(tenantId)
  const base = `/tenants/${tenantId}`
  const { status, revoked } = state.filters
  const all = data.rows
  const agentRows = agentId ? all.filter(row => row.job.agentId === agentId) : all
  const hasRevoked = !agentId && all.some(row => row.job.agentRevoked)
  const scope = !agentId && !revoked ? agentRows.filter(row => !row.job.agentRevoked) : agentRows
  const computers = agentId ? [] : [...new Map(scope.map(row => [row.job.agentId, row.job.agentName ?? tx('Adsız bilgisayar')])).entries()].toSorted((a, b) => a[1].localeCompare(b[1], currentLocale()))
  const engines = [...new Set(scope.map(row => row.job.configuration.engine))]
  const agentFilter = agentId ?? computers.find(([id]) => id === state.filters.agent && computers.length > 1)?.[0]
  const engine = engines.find(item => item === state.filters.engine)
  const list = useClientList(scope, state, {
    searchText: row => agentId ? `${row.job.name} ${row.job.configuration.database}` : `${row.job.name} ${row.job.agentName ?? ''} ${row.job.configuration.database}`,
    filters: {
      status: row => (statusFilters[status as keyof typeof statusFilters] as readonly JobStatus[]).includes(row.status),
      agent: row => !agentFilter || row.job.agentId === agentFilter,
      engine: row => !engine || row.job.configuration.engine === engine,
    },
    comparators, tieBreak: (a, b) => compareText(a.job.name, b.job.name) || compareText(a.job.id, b.job.id), pageSize: state.pageSize,
  })
  const columns = jobColumns({ base, listSearch: urlSearch, includeAgent: !agentId })
  const facets: DataTableFacet[] = [
    statusFacet(scope, status, value => state.setFilter('status', value)),
    ...(!agentId && computers.length > 1 ? [{ key: 'agent', label: tx('Bilgisayar'), value: agentFilter ?? '', onChange: (value: string) => state.setFilter('agent', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...computers.map(([id, name]) => ({ value: id, label: name, count: scope.filter(row => row.job.agentId === id).length })),
    ] }] : []),
    ...(engines.length > 1 ? [{ key: 'engine', label: tx('Kaynak türü'), value: engine ?? '', onChange: (value: string) => state.setFilter('engine', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...engines.map(item => ({ value: item, label: engineLabels[item] ?? item, count: scope.filter(row => row.job.configuration.engine === item).length })),
    ] }] : []),
    ...(!agentId && hasRevoked ? [{ key: 'revoked', label: tx('İptal edilmiş bilgisayarlar'), value: revoked ? 'true' : '', onChange: (value: string) => state.setFilter('revoked', value), options: [
      { value: '', label: tx('Gösterme'), count: all.filter(row => !row.job.agentRevoked).length },
      { value: 'true', label: tx('Göster'), count: all.filter(row => row.job.agentRevoked).length },
    ] }] : []),
  ]
  const create = large && !agentId ? <Link className={buttonVariants()} to={`${base}/backup-jobs/new`}>{tx('Yedekleme işi oluştur')}</Link> : undefined
  const search = agentId
    ? { value: state.search, onChange: state.setSearch, label: tx('Yedekleme işi ara'), placeholder: tx('Yedekleme işi adı') }
    : { value: state.search, onChange: state.setSearch, label: tx('İş, yedekleme bilgisayarı veya veritabanı ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }
  return <QueryState isPending={data.isPending} error={data.error}>
    {!agentId && all.length === 0 ? <DataTable exception="few-rows-one-field" rows={[]} columns={columns} keyExtractor={row => row.job.id} caption={tx('Yedekleme işleri')} emptyMessage={tx('Henüz yedekleme işi oluşturulmadı.')} emptyAction={create}
      sort={sortProps(state)}
      toolbar={state.filtering ? { search, onClear: state.clear } : undefined}
      pagination={{ page: 1, pageSize: state.pageSize, totalCount: 0, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Yedekleme işi sayfaları') }} />
      : <DataTable
        rows={list.rows}
        columns={columns}
        keyExtractor={row => row.job.id}
        caption={agentId ? tx('Bu bilgisayarın yedekleme işleri') : tx('Yedekleme işleri')}
        sort={sortProps(state)}
        filtering={state.filtering}
        emptyMessage={agentId ? tx('Bu bilgisayar için tanımlı yedekleme işi yok.') : tx('Tüm işler iptal edilmiş bilgisayarlara ait.')}
        noResultsMessage={tx('Aramanızla eşleşen iş yok.')}
        onClearFilters={state.filtering ? state.clear : undefined}
        toolbar={{ search, facets, onClear: state.clear }}
        pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Yedekleme işi sayfaları') }}
        details={jobDetails}
        rowActionsLabel={row => row.job.name}
        rowActions={row => <DropdownMenuItem onClick={() => navigate(`${base}/backup-jobs/${encodeURIComponent(row.job.id)}`)}>{tx('İşi aç')}</DropdownMenuItem>}
      />}
  </QueryState>
}

export function BackupJobsPage() {
  return <BackupJobList />
}
