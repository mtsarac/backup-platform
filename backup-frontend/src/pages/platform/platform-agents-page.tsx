import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { RelativeTime } from '@/components/data/relative-time'
import { AccessDenied } from '@/components/auth/access-denied'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import { PageHeader } from '@/components/ui/page-header'
import { platformCrumb } from '@/features/platform/crumbs'
import { usePlatformAgents } from '@/features/platform/hooks'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { platformPaths } from '@/features/platform/paths'
import { TenantPicker } from '@/features/platform/tenant-picker'
import type { PlatformAgent } from '@/features/platform/types'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const agentListConfig = {
  search: true,
  filters: { tenantId: 'text', connectivity: ['online', 'offline', 'unknown'], status: ['PendingEnrollment', 'Active', 'Disabled', 'Revoked'] },
  sort: { first: { hostName: 'asc', tenantName: 'asc', status: 'asc', connectivity: 'asc', lastSeenAt: 'desc', enrolledAt: 'desc' }, default: { key: 'enrolledAt', dir: 'desc' } },
} as const

export function PlatformAgentsPage() {
  useLanguage()
  const state = useListState(agentListConfig)
  const query = usePlatformAgents(toServerQuery(state))
  const data = query.data
  const { tenantId, connectivity, status } = state.filters
  const columns: Column<PlatformAgent>[] = [
    { key: 'hostName', sortable: true, card: 'title', header: tx('Bilgisayar'), wrap: true, render: (agent) => <Link className={linkClass} to={platformPaths.agent(agent.tenantId, agent.agentId)}>{agent.hostName ?? tx('Adsız bilgisayar')}</Link> },
    { key: 'connectivity', sortable: true, card: 'status', header: tx('Bağlantı'), render: (agent) => <StatusBadge domain="agent" status={agent.connectivity} /> },
    { key: 'status', sortable: true, header: tx('Kayıt durumu'), render: (agent) => <StatusBadge domain="agent" status={agent.status} /> },
    { key: 'tenantName', sortable: true, header: tx('Çalışma alanı'), wrap: true, render: (agent) => <Link className={linkClass} to={platformPaths.tenant(agent.tenantId)}>{agent.tenantName}</Link> },
    { key: 'lastSeenAt', sortable: true, header: tx('Son görülme'), render: (agent) => agent.lastSeenAt ? <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı') },
    { key: 'enrolledAt', sortable: true, header: tx('Kayıt zamanı'), render: (agent) => agent.enrolledAt ? <RelativeTime value={agent.enrolledAt} /> : '-' },
  ]
  const connectivityFacet: DataTableFacet = { key: 'connectivity', label: tx('Bağlantı'), value: connectivity, onChange: (value) => state.setFilter('connectivity', value), options: [{ value: '', label: tx('Tümü') }, { value: 'online', label: tx('Çevrimiçi') }, { value: 'offline', label: tx('Çevrimdışı') }, { value: 'unknown', label: tx('Bilinmiyor') }] }
  const statusFacet: DataTableFacet = { key: 'status', label: tx('Kayıt durumu'), value: status, onChange: (value) => state.setFilter('status', value), options: [{ value: '', label: tx('Tümü') }, { value: 'PendingEnrollment', label: tx('Kayıt bekliyor') }, { value: 'Active', label: tx('Etkin') }, { value: 'Disabled', label: tx('Devre dışı') }, { value: 'Revoked', label: tx('İptal edildi') }] }
  const empty = data?.totalCount === 0 && !state.filtering
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Bilgisayar ara'), placeholder: tx('Bilgisayar veya çalışma alanı') },
    facets: [connectivityFacet, statusFacet],
    extra: <TenantPicker value={tenantId} onChange={(value) => state.setFilter('tenantId', value)} />,
    active: state.filtering,
    onClear: state.filtering ? state.clear : undefined,
  }
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx("Yedekleme bilgisayarları")} description={tx("Tüm çalışma alanlarındaki yedekleme bilgisayarları ve çevrimiçi olup olmadıkları. Bu görünüm salt okunurdur.")} />
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={tx('Yedekleme bilgisayarları')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(agent) => `${agent.tenantId}:${agent.agentId}`}
          toolbar={!empty ? toolbar : undefined}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Filtrelere uygun bilgisayar bulunamadı.') : tx('Henüz hiçbir çalışma alanına yedekleme bilgisayarı eklenmedi.')}
          onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data ? { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching } : undefined} />}
  </div>
}
