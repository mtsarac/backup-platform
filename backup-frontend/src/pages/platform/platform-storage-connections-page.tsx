import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Plus, RefreshCw } from 'lucide-react'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { Button } from '@/components/ui/button'
import { AccessDenied } from '@/components/auth/access-denied'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { Notice } from '@/components/ui/notice'
import { CreateManagedTargetDialog } from '@/features/storage-connections/create-dialogs'
import { usePlatformConnectionOps, usePlatformConnections, usePlatformProviders } from '@/features/storage-connections/hooks'
import { platformLockMeaning } from '@/features/storage-connections/labels'
import { PlatformConnectionTable } from '@/features/storage-connections/platform-connection-table'
import { connectionOwnerships, type ConnectionOwnership, type PlatformConnectionFilters } from '@/features/storage-connections/types'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const listConfig = {
  search: true,
  filters: { ownership: [...connectionOwnerships, 'all'], providerType: 'text', enabled: ['true', 'false'], tenantId: 'text' },
  sort: { first: { name: 'asc', provider: 'asc', ownership: 'asc', enabled: 'asc', tenant: 'asc', createdAt: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

/** `ownership` absent = the default view (PlatformManaged); `all` is the explicit unfiltered view. */
function ownershipFilter(value: string): ConnectionOwnership | undefined {
  if (value === 'all') return undefined
  return connectionOwnerships.find((ownership) => ownership === value) ?? 'PlatformManaged'
}

export function PlatformStorageConnectionsPage() {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(listConfig)
  const { ownership, providerType, enabled, tenantId } = state.filters
  const filters: PlatformConnectionFilters = {
    ...toServerQuery(state),
    ownership: ownershipFilter(ownership),
    enabled: enabled === 'true' ? true : enabled === 'false' ? false : undefined,
  }
  const query = usePlatformConnections(filters)
  const providers = usePlatformProviders()
  const ops = usePlatformConnectionOps()
  const [adding, setAdding] = useState(false)
  const data = query.data
  const ownershipNames: Record<string, string> = { PlatformManaged: tx("Platform yönetimli"), TenantManaged: tx("Tenant yönetimli"), all: tx("Tümü") }
  const providerNames: Record<string, string> = { all: tx("Tümü"), ...Object.fromEntries((providers.data?.items ?? []).map((provider) => [provider.providerType, tx(provider.displayName)])) }
  const enabledNames: Record<string, string> = { all: tx("Tümü"), true: tx("Etkin"), false: tx("Devre dışı") }

  return <div className="space-y-6">
    <div className="flex flex-wrap justify-end gap-2">
      <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw className={`size-4 ${query.isFetching ? 'animate-spin motion-reduce:animate-none' : ''}`} aria-hidden="true" />{tx("Yenile")}</Button>
      {large && <Button onClick={() => setAdding(true)}><Plus className="size-4" aria-hidden="true" />{tx("Yönetilen hedef ekle")}</Button>}
    </div>
    <Notice tone="info">{tx(platformLockMeaning)}</Notice>
    <ListToolbar state={state} label={tx("Depolama hedefi filtreleri")} total={data?.totalCount}
      search={{ label: tx("Depolama hedefi ara"), placeholder: tx("Ad, sağlayıcı veya çalışma alanı") }}
      footer={tenantId ? <span className="text-sm text-text-muted">{tx("Tek bir çalışma alanına göre filtrelendi.")}</span> : undefined}>
      <Field label={tx("Sahiplik")}>{(control) =>
        <Select value={ownershipFilter(ownership) ?? 'all'} onValueChange={(value) => state.setFilter('ownership', value === 'PlatformManaged' ? '' : String(value))}>
          <SelectTrigger {...control}><SelectValue>{(value: string) => ownershipNames[value]}</SelectValue></SelectTrigger>
          <SelectContent>{Object.entries(ownershipNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
        </Select>}
      </Field>
      <Field label={tx("Depolama sağlayıcısı")}>{(control) =>
        <Select value={providerType || 'all'} onValueChange={(value) => state.setFilter('providerType', value === 'all' ? '' : String(value))}>
          <SelectTrigger {...control}><SelectValue>{(value: string) => providerNames[value] ?? value}</SelectValue></SelectTrigger>
          <SelectContent>{Object.entries(providerNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
        </Select>}
      </Field>
      <Field label={tx("Durum")}>{(control) =>
        <Select value={enabled || 'all'} onValueChange={(value) => state.setFilter('enabled', value === 'all' ? '' : String(value))}>
          <SelectTrigger {...control}><SelectValue>{(value: string) => enabledNames[value]}</SelectValue></SelectTrigger>
          <SelectContent>{Object.entries(enabledNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
        </Select>}
      </Field>
    </ListToolbar>

    {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} />
      : <PlatformConnectionTable rows={data?.items ?? []} providers={providers.data?.items ?? []} ops={ops} showTenant sort={sortProps(state)} isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
        emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : tx("Kriterlere uygun depolama hedefi bulunamadı.")}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching }} />}

    {adding && <CreateManagedTargetDialog onClose={() => setAdding(false)} />}
  </div>
}
