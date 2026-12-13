import type { ReactNode } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge, type StatusBadgeVariant } from '@/components/ui/status-badge'
import { buttonVariants } from '@/components/ui/button-variants'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { linkClass } from '@/components/ui/form-styles'
import { jobStatusLabel, type JobStatus } from '@/features/backup-jobs/job-status'
import { engineLabels } from '@/features/discovery/status'
import { compareDate, compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import type { ProtectionRow } from '@/features/dashboard/protection'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'
import { useJobRows } from '@/pages/dashboard/use-protection'

const statusFilters = { current: ['current'], attention: ['attention'], first: ['first'], running: ['running'], manual: ['manual'], inactive: ['paused'] } as const
const statusFilterKeys = Object.keys(statusFilters) as (keyof typeof statusFilters)[]
const statusVariant: Record<JobStatus, StatusBadgeVariant> = { revoked: 'neutral', attention: 'error', running: 'running', first: 'neutral', manual: 'neutral', paused: 'neutral', current: 'success' }
const listConfig = {
  search: true,
  filters: { status: statusFilterKeys, agent: 'text', engine: 'text', revoked: ['true'] },
  sort: { first: { name: 'asc', agent: 'asc', last: 'desc', next: 'asc', created: 'desc' }, default: { key: 'created', dir: 'desc' } },
} as const

const nextAt = ({ job }: ProtectionRow) => job.enabled && !job.agentRevoked && job.schedule?.enabled !== false ? job.nextOccurrenceAt ?? job.schedule?.nextOccurrenceAt : null
const order = (by: (a: ProtectionRow, b: ProtectionRow) => number) => (a: ProtectionRow, b: ProtectionRow) =>
  a.job.agentRevoked !== b.job.agentRevoked ? (a.job.agentRevoked ? Infinity : -Infinity)
    : by(a, b)
const comparators = {
  name: order((a, b) => compareText(a.job.name, b.job.name)),
  agent: order((a, b) => compareText(a.job.agentName, b.job.agentName)),
  last: order((a, b) => compareDate(a.lastSuccessAt, b.lastSuccessAt)),
  next: order((a, b) => compareDate(nextAt(a), nextAt(b))),
  created: order((a, b) => compareDate(a.job.createdAt, b.job.createdAt)),
}

const statusLabel = (key: keyof typeof statusFilters) => key === 'inactive' ? tx('Pasif') : jobStatusLabel(statusFilters[key][0])

function jobDetails(row: ProtectionRow) {
  const { job } = row
  return [
    { label: tx('İş kimliği'), value: job.id },
    { label: tx('Bilgisayar kimliği'), value: job.agentId },
    { label: tx('Veritabanı'), value: job.configuration.database || '-' },
    { label: tx('Veritabanı türü'), value: job.configuration.engine },
    { label: tx('Sunucu'), value: job.configuration.host },
    { label: tx('Bağlantı noktası'), value: String(job.configuration.port) },
    { label: tx('Zamanlama'), value: job.schedule?.cronExpression ?? '-' },
    { label: tx('Oluşturulma zamanı'), value: formatDateTime(job.createdAt) },
  ]
}

export function BackupJobsPage() {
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
  const hasRevoked = all.some(row => row.job.agentRevoked)
  const scope = revoked ? all : all.filter(row => !row.job.agentRevoked)
  const computers = [...new Map(scope.map(row => [row.job.agentId, row.job.agentName ?? tx('Adsız bilgisayar')])).entries()].toSorted((a, b) => a[1].localeCompare(b[1], currentLocale()))
  const engines = [...new Set(scope.map(row => row.job.configuration.engine))]
  const agentId = computers.find(([id]) => id === state.filters.agent && computers.length > 1)?.[0]
  const engine = engines.find(item => item === state.filters.engine)
  const list = useClientList(scope, state, {
    searchText: row => `${row.job.name} ${row.job.agentName ?? ''} ${row.job.configuration.database}`,
    filters: {
      status: row => (statusFilters[status as keyof typeof statusFilters] as readonly JobStatus[]).includes(row.status),
      agent: row => !agentId || row.job.agentId === agentId,
      engine: row => !engine || row.job.configuration.engine === engine,
    },
    comparators, tieBreak: (a, b) => compareText(a.job.name, b.job.name) || compareText(a.job.id, b.job.id), pageSize: state.pageSize,
  })

  const muted = (row: ProtectionRow, node: ReactNode) => row.job.agentRevoked ? <span className="text-muted-foreground">{node}</span> : node
  const columns: Column<ProtectionRow>[] = [
    { key: 'name', header: tx('Ad'), sortable: true, card: 'title', wrap: true, render: row => <Link className={`font-medium ${linkClass}`} state={{ listSearch: urlSearch }} to={`${base}/backup-jobs/${encodeURIComponent(row.job.id)}`}>{row.job.name}</Link> },
    { key: 'status', header: tx('Durum'), card: 'status', render: row => <StatusBadge variant={statusVariant[row.status]}>{jobStatusLabel(row.status, row.percent)}</StatusBadge> },
    { key: 'agent', header: tx('Bilgisayar'), sortable: true, render: row => muted(row, row.job.agentName ?? tx('Adsız bilgisayar')) },
    { key: 'database', header: tx('Veritabanı'), render: row => muted(row, row.job.configuration.database || '-') },
    { key: 'last', header: tx('Son yedek'), sortable: true, render: row => muted(row, <RelativeTime value={row.lastSuccessAt} />) },
    { key: 'next', header: tx('Sonraki yedek'), sortable: true, render: row => muted(row, <RelativeTime value={nextAt(row)} />) },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: row => muted(row, <RelativeTime value={row.job.createdAt} />) },
  ]
  const facets: DataTableFacet[] = [
    { key: 'status', label: tx('Durum'), value: status, onChange: value => state.setFilter('status', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...statusFilterKeys.map(key => ({ value: key, label: statusLabel(key), count: scope.filter(row => (statusFilters[key] as readonly JobStatus[]).includes(row.status)).length })),
    ] },
    ...(computers.length > 1 ? [{ key: 'agent', label: tx('Bilgisayar'), value: agentId ?? '', onChange: (value: string) => state.setFilter('agent', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...computers.map(([id, name]) => ({ value: id, label: name, count: scope.filter(row => row.job.agentId === id).length })),
    ] }] : []),
    ...(engines.length > 1 ? [{ key: 'engine', label: tx('Veritabanı türü'), value: engine ?? '', onChange: (value: string) => state.setFilter('engine', value), options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...engines.map(item => ({ value: item, label: engineLabels[item] ?? item, count: scope.filter(row => row.job.configuration.engine === item).length })),
    ] }] : []),
    ...(hasRevoked ? [{ key: 'revoked', label: tx('İptal edilmiş bilgisayarlar'), value: revoked ? 'true' : '', onChange: (value: string) => state.setFilter('revoked', value), options: [
      { value: '', label: tx('Gösterme'), count: all.filter(row => !row.job.agentRevoked).length },
      { value: 'true', label: tx('Göster'), count: all.filter(row => row.job.agentRevoked).length },
    ] }] : []),
  ]
  const create = large ? <Link className={buttonVariants()} to={`${base}/backup-jobs/new`}>{tx('Yedekleme işi oluştur')}</Link> : undefined
  return <QueryState isPending={data.isPending} error={data.error}>
    {all.length === 0 ? <DataTable rows={[]} columns={columns} keyExtractor={row => row.job.id} caption={tx('Yedekleme işleri')} emptyMessage={tx('Henüz yedekleme işi oluşturulmadı.')} emptyAction={create} />
      : <DataTable
        rows={list.rows}
        columns={columns}
        keyExtractor={row => row.job.id}
        caption={tx('Yedekleme işleri')}
        sort={sortProps(state)}
        filtering={state.filtering}
        emptyMessage={tx('Tüm işler iptal edilmiş bilgisayarlara ait.')}
        noResultsMessage={tx('Aramanızla eşleşen iş yok.')}
        onClearFilters={state.filtering ? state.clear : undefined}
        toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('İş, yedekleme bilgisayarı veya veritabanı ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }, facets, onClear: state.clear }}
        pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Yedekleme işi sayfaları') }}
        details={jobDetails}
        rowActionsLabel={row => row.job.name}
        rowActions={row => <DropdownMenuItem onClick={() => navigate(`${base}/backup-jobs/${encodeURIComponent(row.job.id)}`)}>{tx('İşi aç')}</DropdownMenuItem>}
      />}
  </QueryState>
}
