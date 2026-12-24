import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { Plus } from 'lucide-react'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { CreateManagedTargetDialog } from './create-dialogs'
import { usePlatformConnectionOps, usePlatformProviders, usePlatformTenantConnections } from './hooks'
import { PlatformConnectionTable } from './platform-connection-table'
import type { DataTableFacet } from '@/components/data/data-table'
import { compareText } from '@/features/lists/compare'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useClientList } from '@/features/lists/use-client-list'
import { connectionDisplayName } from './labels'

const listConfig = {
  search: true,
  filters: { provider: 'text' },
  sort: { first: { name: 'asc' }, default: { key: 'name', dir: 'asc' } },
  paramPrefix: 'tenant-connections-',
} as const

export function PlatformTenantConnections({ tenantId, tenantName, editable: allowed = true }: { tenantId: string; tenantName: string; editable?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const editable = allowed && large
  const connections = usePlatformTenantConnections(tenantId)
  const providers = usePlatformProviders()
  const ops = usePlatformConnectionOps()
  const [adding, setAdding] = useState(false)
  const state = useListState(listConfig)
  const all = connections.data?.items ?? []
  const provider = state.filters.provider
  const providersPresent = [...new Map(all.map(item => [item.providerType, item.providerDisplayName])).entries()]
  const list = useClientList(all, state, {
    searchText: item => `${connectionDisplayName(item)} ${item.providerDisplayName}`,
    filters: { provider: item => !provider || item.providerType === provider },
    comparators: {
      name: (a, b) => compareText(connectionDisplayName(a), connectionDisplayName(b)),
    },
    tieBreak: (a, b) => compareText(a.id, b.id),
    pageSize: state.pageSize,
  })
  const facets: DataTableFacet[] = [{ key: 'provider', label: tx('Sağlayıcı'), value: provider, options: [
    { value: '', label: tx('Tümü'), count: all.length },
    ...providersPresent.map(([value, label]) => ({ value, label: tx(label), count: all.filter(item => item.providerType === value).length })),
  ], onChange: value => state.setFilter('provider', value) }]
  return <Section card flush title={tx("Depolama bağlantıları")} description={tx("Tenant'ın backup hedefleri. Devre dışı bırakmak yalnızca yeni backup'ları engeller; mevcut Replica'lar silinmez.")}
    actions={editable && <Button variant="outline" size="sm" onClick={() => setAdding(true)}><Plus className="size-3.5" aria-hidden="true" />{tx("Managed target ekle")}</Button>}>
    {isForbidden(connections.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <PlatformConnectionTable rows={list.rows} providers={providers.data?.items ?? []} ops={ops} showTenant={false} isPending={connections.isPending} error={connections.error} onRetry={() => void connections.refetch()}
          emptyMessage={tx("Bu tenant için depolama bağlantısı yok.")} sort={sortProps(state)}
          toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('Bağlantı ara'), placeholder: tx('Ad veya sağlayıcı') }, facets, active: state.filtering, onClear: state.clear }}
          pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize }} />}
    {adding && <CreateManagedTargetDialog tenant={{ tenantId, name: tenantName }} onClose={() => setAdding(false)} />}
  </Section>
}
