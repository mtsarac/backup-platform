import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { PageHeader } from '@/components/ui/page-header'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAgents } from '@/features/agents/hooks'
import type { Agent } from '@/features/agents/types'
import { AgentsTabs } from '@/features/agents/agents-tabs'
import { AddAgentDialog } from '@/features/agents/add-agent-dialog'
import { linkClass } from '@/components/ui/form-styles'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { compareDate, compareNumber, compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { formatDateTime } from '@/lib/format'
import { headerBadge, type ProtectionRow } from '@/features/dashboard/protection'
import { useJobRows } from '@/pages/dashboard/use-protection'

const connectivities = ['online', 'offline', 'unknown'] as const
const listConfig = {
  search: true,
  filters: { connectivity: connectivities, revoked: ['true'] },
  sort: { first: { name: 'asc', status: 'asc', platform: 'asc', version: 'asc', lastSeen: 'desc', jobs: 'desc', protection: 'asc', enrolled: 'desc' }, default: { key: 'enrolled', dir: 'desc' } },
} as const

const agentName = (agent: Agent) => agent.hostName ?? tx('Adsız bilgisayar')
const statusRank = (agent: Agent) => agent.status === 'Revoked' ? connectivities.length : connectivities.indexOf(agent.connectivity)
const protectionRank = (rows: readonly ProtectionRow[]) => {
  const badge = headerBadge(rows)
  return badge === 'attention' ? 0 : badge === 'first' ? 1 : badge === 'current' ? 2 : 3
}
const comparators = {
  name: (a: Agent, b: Agent) => compareText(agentName(a), agentName(b)),
  status: (a: Agent, b: Agent) => compareNumber(statusRank(a), statusRank(b)),
  platform: (a: Agent, b: Agent) => compareText(a.platform ?? '', b.platform ?? ''),
  version: (a: Agent, b: Agent) => compareText(a.agentVersion ?? '', b.agentVersion ?? ''),
  lastSeen: (a: Agent, b: Agent) => compareDate(a.lastSeenAt, b.lastSeenAt),
  enrolled: (a: Agent, b: Agent) => compareDate(a.enrolledAt, b.enrolledAt),
}
function protectionBadge(rows: readonly ProtectionRow[]) {
  const badge = headerBadge(rows)
  if (badge === 'attention') return <StatusBadge variant="error">{tx('Dikkat gerekiyor')}</StatusBadge>
  if (badge === 'first') return <StatusBadge variant="neutral">{tx('İlk yedek bekliyor')}</StatusBadge>
  if (badge === 'current') return <StatusBadge variant="success">{tx('Korunuyor')}</StatusBadge>
  return <span className="text-muted-foreground">{tx('İş yok')}</span>
}

function agentDetails(agent: Agent) {
  return [
    { label: tx('Bilgisayar kimliği'), value: agent.agentId },
    { label: tx('Platform'), value: agent.platform ?? '-' },
    { label: tx('Aracı sürümü'), value: agent.agentVersion ?? '-' },
    { label: tx('Protokol sürümü'), value: agent.protocolVersion ?? '-' },
    { label: tx('İşletim sistemi'), value: agent.osDescription ?? '-' },
    { label: tx('Çalışma zamanı'), value: agent.runtimeVersion ?? '-' },
    { label: tx('Son görülme'), value: agent.lastSeenAt ? formatDateTime(agent.lastSeenAt) : '-' },
    { label: tx('Eklenme'), value: agent.enrolledAt ? formatDateTime(agent.enrolledAt) : '-' },
  ]
}

export function ClientsPage() {
  useLanguage()
  const large = useLargeScreen()
  const navigate = useNavigate()
  const { tenantId } = useTenant()
  const state = useListState(listConfig)
  const { connectivity, revoked } = state.filters
  const query = useAgents(tenantId, Boolean(revoked))
  const [addingTenant, setAddingTenant] = useState<string | null>(null)
  const protection = useJobRows(tenantId)
  const jobsByAgent = new Map<string, ProtectionRow[]>()
  for (const row of protection.rows) jobsByAgent.set(row.job.agentId, [...(jobsByAgent.get(row.job.agentId) ?? []), row])
  const jobsFor = (agent: Agent) => jobsByAgent.get(agent.agentId) ?? []
  const all = query.data ?? []
  const mergedComparators = {
    ...comparators,
    jobs: (a: Agent, b: Agent) => compareNumber(jobsFor(a).length, jobsFor(b).length),
    protection: (a: Agent, b: Agent) => compareNumber(protectionRank(jobsFor(a)), protectionRank(jobsFor(b))),
  }
  const list = useClientList(all, state, {
    searchText: agentName,
    filters: { connectivity: agent => agent.connectivity === connectivity },
    comparators: mergedComparators,
    tieBreak: (a, b) => compareText(agentName(a), agentName(b)) || compareText(a.agentId, b.agentId), pageSize: state.pageSize,
  })
  const labels: Record<string, string> = { all: tx("Tümü"), online: tx("Çevrimiçi"), offline: tx("Çevrimdışı"), unknown: tx("Bilinmiyor") }
  const count = (value: string) => value === 'all' ? all.length : all.filter(agent => agent.connectivity === value).length
  const connectivityFacet: DataTableFacet = {
    key: 'connectivity', label: tx('Durum'), value: connectivity,
    onChange: value => state.setFilter('connectivity', value === 'all' ? '' : value),
    options: Object.entries(labels).map(([value, label]) => ({ value, label, count: value === 'all' ? all.length : count(value) })),
  }
  const revokedFacet: DataTableFacet = {
    key: 'revoked', label: tx('İptal edilenler'), value: revoked ? 'true' : 'all',
    onChange: value => state.setFilter('revoked', value === 'all' ? '' : value),
    options: [{ value: 'all', label: tx('Gösterme') }, { value: 'true', label: tx('Göster') }],
  }
  const columns: Column<Agent>[] = [
    { key: 'name', header: tx('Bilgisayar'), sortable: true, card: 'title', wrap: true, render: (agent) => <Link className={linkClass} to={`/tenants/${tenantId}/agents/${agent.agentId}`}>{agentName(agent)}</Link> },
    { key: 'status', card: 'status', header: tx('Durum'), sortable: true, render: (agent) => agent.status === 'Revoked' ? <StatusBadge domain="agent" status="Revoked" /> : <div className="flex flex-wrap items-center gap-1.5"><StatusBadge domain="agent" status={agent.connectivity} />{agent.status !== 'Active' && <StatusBadge domain="agent" status={agent.status} />}</div> },
    { key: 'platform', header: tx('Platform'), sortable: true, render: (agent) => agent.platform || '-' },
    { key: 'version', header: tx('Sürüm'), sortable: true, render: (agent) => agent.agentVersion ?? '-' },
    { key: 'lastSeen', header: tx('Son görülme'), sortable: true, render: (agent) => agent.lastSeenAt ? <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı') },
    { key: 'jobs', header: tx('İş sayısı'), sortable: true, numeric: true, render: (agent) => jobsFor(agent).length },
    { key: 'protection', header: tx('Koruma'), sortable: true, render: (agent) => protectionBadge(jobsFor(agent)) },
    { key: 'enrolled', header: tx('Eklenme'), sortable: true, render: (agent) => <RelativeTime value={agent.enrolledAt} /> },
  ]
  const empty = query.data?.length === 0
  const addButton = large ? <Button onClick={() => setAddingTenant(tenantId)}>{tx("Yedekleme bilgisayarı ekle")}</Button> : null
  return <div className="space-y-6">
    <PageHeader title={tx("Bilgisayarlar")} description={tx("Veritabanı yedeklerini alan bilgisayarlar ve açık olup olmadıkları.")} actions={!empty && addButton} />
    <AgentsTabs />
    <DataTable
      rows={list.rows}
      columns={columns}
      keyExtractor={(agent) => agent.agentId}
      caption={tx("Yedekleme bilgisayarları")}
      sort={sortProps(state)}
      isPending={query.isPending}
      isFetching={query.isFetching}
      error={query.error}
      onRetry={() => void query.refetch()}
      filtering={state.filtering}
      emptyMessage={tx("Henüz yedekleme bilgisayarı eklenmedi.")}
      noResultsMessage={tx('Filtrelere uygun bilgisayar bulunamadı.')}
      emptyAction={empty ? addButton : undefined}
      onClearFilters={state.filtering ? state.clear : undefined}
      toolbar={empty ? undefined : {
        search: { value: state.search, onChange: state.setSearch, label: tx("Bilgisayar ara"), placeholder: tx("Bilgisayar adı") },
        facets: [connectivityFacet, revokedFacet],
        onClear: state.clear,
      }}
      pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize }}
      details={agentDetails}
      rowActions={(agent) => <DropdownMenuItem onClick={() => navigate(`/tenants/${tenantId}/agents/${agent.agentId}`)}>{tx('Bilgisayarı aç')}</DropdownMenuItem>}
    />
    {addingTenant === tenantId && <AddAgentDialog key={tenantId} tenantId={tenantId} onClose={() => setAddingTenant(null)} />}
  </div>
}
