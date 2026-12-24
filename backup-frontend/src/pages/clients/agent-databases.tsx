import { useQueries } from '@tanstack/react-query'
import { tx, useLanguage } from '@/lib/i18n'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { StatusBadge } from '@/components/ui/status-badge'
import { Section } from '@/components/ui/section'
import { Notice } from '@/components/ui/notice'
import { AccessPill } from '@/features/discovery/access-pill'
import { getDiscoveryInstance } from '@/features/discovery/api'
import { discoveryKeys, useDiscoveryInstances } from '@/features/discovery/hooks'
import { databaseAvailability, engineLabels, isStaleList } from '@/features/discovery/status'
import type { DiscoveryInstanceDetail, DiscoveryInstanceSummary } from '@/features/discovery/types'
import { compareNumber, compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'

type RowKind = 'available' | 'covered' | 'unavailable' | 'stale' | 'locked'
interface DatabaseRow { key: string; database: string; server: string; engine: string; access: string; accessReasonCode: string | null; kind: RowKind; reason: string | null }

const listConfig = {
  search: true,
  filters: { server: 'text', status: ['available', 'covered', 'unavailable', 'stale', 'locked'] },
  sort: { first: { database: 'asc', server: 'asc', status: 'asc' }, default: { key: 'server', dir: 'asc' } },
} as const

const statusRank: Record<RowKind, number> = { unavailable: 0, locked: 1, stale: 2, covered: 3, available: 4 }
const comparators = {
  database: (a: DatabaseRow, b: DatabaseRow) => compareText(a.database, b.database),
  server: (a: DatabaseRow, b: DatabaseRow) => compareText(a.server, b.server) || compareText(a.database, b.database),
  status: (a: DatabaseRow, b: DatabaseRow) => compareNumber(statusRank[a.kind], statusRank[b.kind]),
}
const kindLabel = (kind: RowKind) => kind === 'available' ? tx('Yedeklenebilir') : kind === 'covered' ? tx('Zaten yedekleniyor') : kind === 'stale' ? tx('Son bilinen liste') : tx('Yedeklenemez')

function rowsFor(instance: DiscoveryInstanceSummary, detail: DiscoveryInstanceDetail | undefined): DatabaseRow[] {
  const base = { server: instance.displayName, engine: instance.engine, access: instance.access, accessReasonCode: instance.accessReasonCode }
  if (detail === undefined) return []
  if (isStaleList(detail)) return detail.databases.map(database => ({ ...base, key: `${instance.id}:${database.name}`, database: database.name, kind: 'stale', reason: null }))
  return detail.databases.map(database => {
    const { kind, reason } = databaseAvailability(database, detail)
    return { ...base, key: `${instance.id}:${database.name}`, database: database.name, kind, reason }
  })
}

export function AgentDatabases({ agentId, supported }: { agentId: string; supported: boolean }) {
  useLanguage()
  const { tenantId } = useTenant()
  const instances = useDiscoveryInstances({ agentId }, supported)
  const items = instances.data?.items ?? []
  const listed = items.filter(item => item.access !== 'CredentialsRequired')
  const details = useQueries({ queries: listed.map(instance => ({
    queryKey: discoveryKeys.instance(tenantId, instance.id),
    queryFn: ({ signal }: { signal: AbortSignal }) => getDiscoveryInstance(tenantId, instance.id, signal),
  })) })
  const state = useListState(listConfig)
  const rows: DatabaseRow[] = [
    ...listed.flatMap((instance, index) => rowsFor(instance, details[index]?.data)),
    ...items.filter(item => item.access === 'CredentialsRequired').map(instance => ({
      key: instance.id, database: tx('Liste alınamadı'), server: instance.displayName, engine: instance.engine,
      access: instance.access, accessReasonCode: instance.accessReasonCode, kind: 'locked' as const, reason: null,
    })),
  ]
  const servers = [...new Set(rows.map(row => row.server))]
  const server = servers.find(item => item === state.filters.server)
  const { status } = state.filters
  const list = useClientList(rows, state, {
    searchText: row => `${row.database} ${row.server}`,
    filters: { server: row => !server || row.server === server, status: row => !status || row.kind === status },
    comparators, tieBreak: (a, b) => compareText(a.server, b.server) || compareText(a.database, b.database) || compareText(a.key, b.key), pageSize: state.pageSize,
  })
  const columns: Column<DatabaseRow>[] = [
    { key: 'database', header: tx('Veritabanı'), sortable: true, card: 'title', wrap: true, render: row => <div className="min-w-0">
      <span className="font-medium text-foreground">{row.database}</span>
      {row.reason && <p className="text-sm text-muted-foreground">{row.reason}</p>}
    </div> },
    { key: 'server', header: tx('Sunucu'), sortable: true, wrap: true, render: row => row.server },
    { key: 'engine', header: tx('Tür'), render: row => engineLabels[row.engine] ?? row.engine },
    { key: 'status', header: tx('Durum'), card: 'status', sortable: true, render: row => row.kind === 'locked'
      ? <AccessPill status={row.access as DiscoveryInstanceSummary['access']} reasonCode={row.accessReasonCode} />
      : <StatusBadge level={row.kind === 'available' ? 'safe' : row.kind === 'covered' ? 'info' : row.kind === 'unavailable' ? 'attention' : 'neutral'}>{kindLabel(row.kind)}</StatusBadge> },
  ]
  const facets: DataTableFacet[] = [
    ...(servers.length > 1 ? [{ key: 'server', label: tx('Sunucu'), value: server ?? '', onChange: (value: string) => state.setFilter('server', value), options: [
      { value: '', label: tx('Tümü'), count: rows.length },
      ...servers.map(name => ({ value: name, label: name, count: rows.filter(row => row.server === name).length })),
    ] }] : []),
    { key: 'status', label: tx('Durum'), value: status, onChange: value => state.setFilter('status', value), options: [
      { value: '', label: tx('Tümü'), count: rows.length },
      ...(['available', 'covered', 'unavailable', 'stale', 'locked'] as const).map(kind => ({ value: kind, label: kindLabel(kind), count: rows.filter(row => row.kind === kind).length })),
    ] },
  ]
  const loaded = details.map(result => result.data).filter((detail): detail is DiscoveryInstanceDetail => Boolean(detail))
  const staleDetails = loaded.filter(isStaleList)
  const hasUnknownTime = staleDetails.some(detail => !detail.databasesCheckedAt)
  const knownTimes = staleDetails.map(detail => detail.databasesCheckedAt).filter((at): at is string => Boolean(at))
  const lastDataAt = hasUnknownTime ? null : knownTimes.reduce<string>((oldest, at) => Date.parse(at) < Date.parse(oldest) ? at : oldest, knownTimes[0] ?? '')
  const partial = staleDetails.length > 0 && loaded.length > staleDetails.length
  return <Section card title={tx('Bu bilgisayarda bulunan veritabanları')} flush>
    {!supported
      ? <Notice tone="info">{tx('Bu bilgisayar veritabanı keşfini desteklemiyor.')}</Notice>
      : <QueryState isPending={instances.isPending} error={instances.error}>
        <DataTable rows={list.rows} columns={columns} keyExtractor={row => row.key} caption={tx('Bulunan veritabanları')}
          staleData={staleDetails.length > 0 ? { lastDataAt, partial } : undefined}
          sort={sortProps(state)} filtering={state.filtering}
          emptyMessage={tx('Bu bilgisayarda henüz veritabanı bulunamadı.')} noResultsMessage={tx('Aramanızla eşleşen veritabanı yok.')}
          onClearFilters={state.filtering ? state.clear : undefined}
          toolbar={rows.length > 0 || state.filtering ? { search: { value: state.search, onChange: state.setSearch, label: tx('Veritabanı ara'), placeholder: tx('Veritabanı adı') }, facets, onClear: state.clear } : undefined}
          pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Veritabanı sayfaları') }} />
      </QueryState>}
  </Section>
}
