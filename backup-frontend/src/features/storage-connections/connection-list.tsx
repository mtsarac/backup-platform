import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import { MoreHorizontal } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { useState } from 'react'
import { useClientTable } from '@/features/lists/use-client-table'
import { DataTable } from '@/components/data/data-table'
import { RelativeTime } from '@/components/data/relative-time'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { linkClass, rowLinkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useTenant } from '@/features/tenancy/use-tenant'
import { CapacityPill, HealthBadge } from './connection-parts'
import { useTenantConnectionCapacity, useTenantConnectionOps, useTenantConnections } from './hooks'
import { connectionDisplayName, connectionHealth, platformLockState, showsDefaultBadge } from './labels'
import { ProviderIcon } from './provider-icon'
import { connectionPath } from '@/lib/routes'
import type { ConnectionView } from './types'
import { formatBytes } from '@/lib/format'
import { cn } from '@/lib/utils'
import { actionName } from '@/lib/accessible-name'

function CapacityCell({ connection }: { connection: ConnectionView }) {
  return connection.providerType === 'central' ? '-' : <MeasuredCapacity connection={connection} />
}

function MeasuredCapacity({ connection }: { connection: ConnectionView }) {
  useLanguage()
  const { data: capacity } = useTenantConnectionCapacity(connection.id)
  if (!capacity) return '-'
  if (capacity.status === 'Pending') return <span role="status" className="text-sm text-muted-foreground">{tx("Yedekleme bilgisayarı yanıtı bekleniyor")}</span>
  return <span className="flex flex-wrap items-center gap-2">{capacity.freeBytes != null ? formatBytes(capacity.freeBytes) : '-'}<CapacityPill status={capacity.status} /></span>
}

function LastTestCell({ connection }: { connection: ConnectionView }) {
  useLanguage()
  if (connectionHealth(connection).key === 'untested') return '-'
  return connection.lastTest ? <RelativeTime value={connection.lastTest.testedAt} /> : tx('Henüz test edilmedi')
}

export function ConnectionList() {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const connections = useTenantConnections()
  const ops = useTenantConnectionOps()
  const list = connections.data?.items ?? []
  const testing = ops.test.isPending ? ops.test.variables : undefined

  const [providerFilter, setProviderFilter] = useState('')
  const filtered = providerFilter ? list.filter(connection => connection.providerType === providerFilter) : list
  const table = useClientTable<ConnectionView, 'name' | 'health' | 'lastTest' | 'provider'>({
    rows: filtered,
    searchText: connection => `${connectionDisplayName(connection)} ${connection.providerDisplayName} ${connection.ownership}`,
    sortValue: (connection, key) => key === 'name' ? connectionDisplayName(connection) : key === 'health' ? connectionHealth(connection).key : key === 'lastTest' ? connection.lastTest?.testedAt ?? null : connection.providerDisplayName,
    first: { name: 'asc', health: 'asc', lastTest: 'desc', provider: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<ConnectionView>[] = [
    { key: 'name', header: tx('Ad'), card: 'title', width: 'w-[17%]', sortable: true, render: connection => <span className={cn('flex flex-wrap items-center gap-x-2 gap-y-1', large && !connection.administrativelyDisabled && 'flex-nowrap')}>
      <ProviderIcon providerType={connection.providerType} />
      <Link to={connectionPath(tenantId, connection.id)} title={connectionDisplayName(connection)} className={`${linkClass} ${rowLinkClass} min-w-control`}><span className="truncate">{connectionDisplayName(connection)}</span></Link>
      {showsDefaultBadge(connection) && <Badge tone="accent">{tx("Varsayılan")}</Badge>}
      {connection.administrativelyDisabled && <span className="basis-full text-sm text-muted-foreground">{tx(platformLockState)}</span>}
    </span> },
    { key: 'health', header: tx('Durum'), card: 'status', width: 'w-[14%]', wrap: true, sortable: true, render: connection => <HealthBadge connection={connection} /> },
    { key: 'capacity', hideBelowWide: true, header: tx('Boş alan'), wrap: true, render: connection => <CapacityCell connection={connection} /> },
    { key: 'lastTest', hideBelowWide: true, header: tx('Son test'), sortable: true, render: connection => <LastTestCell connection={connection} /> },
    { key: 'provider', header: tx('Sağlayıcı'), width: 'w-[23%]', sortable: true, render: connection => <span title={tx(connection.providerDisplayName)} className={large ? 'block truncate' : undefined}>{tx(connection.providerDisplayName)}</span> },
    { key: 'ownership', header: tx('Yönetim'), width: 'w-[14%]', render: connection => <StatusBadge domain="ownership" status={connection.ownership}>{large ? connection.ownership === 'PlatformManaged' ? tx('Platform') : tx('Çalışma alanı') : undefined}</StatusBadge> },
    ...(large ? [{ key: 'actions', header: tx('İşlemler'), card: 'actions' as const, render: (connection: ConnectionView) => <DropdownMenu>
      <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), connectionDisplayName(connection))} />}>
        <MoreHorizontal aria-hidden="true" className="size-4" />
      </DropdownMenuTrigger>
      <DropdownMenuContent>
        <DropdownMenuItem render={<Link to={connectionPath(tenantId, connection.id)} />}>{tx('Aç')}</DropdownMenuItem>
        {connection.permissions.canTest && <DropdownMenuItem disabled={testing?.id === connection.id} onClick={() => ops.test.mutate(connection)}>{tx('Test et')}</DropdownMenuItem>}
      </DropdownMenuContent>
    </DropdownMenu> }] : []),
  ]

  return <Section card flush title={tx("Depolama bağlantıları")} description={tx("Yedeklerinizin yazıldığı yerler.")}>
    <div className="space-y-4">
      {testing && <Notice>{tx("“{0}” test ediliyor…", { '0': connectionDisplayName(testing) })}</Notice>}
      {ops.test.isError && ops.test.variables && <ErrorNotice title={tx("“{0}” test edilemedi", { '0': connectionDisplayName(ops.test.variables) })} error={ops.test.error} scope="storageConnection" />}
      <DataTable rows={table.items} columns={columns} keyExtractor={connection => connection.id} caption={tx("Depolama bağlantıları")}
        sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'health' | 'lastTest' | 'provider', dir) }}
        toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Bağlantı ara'), placeholder: tx('Ad veya sağlayıcı') }, facets: [{ key: 'provider', label: tx('Sağlayıcı'), value: providerFilter, options: [{ value: '', label: tx('Tümü') }, ...[...new Map(list.map(connection => [connection.providerType, connection.providerDisplayName])).entries()].map(([value, label]) => ({ value, label: tx(label) }))], onChange: value => { setProviderFilter(value); table.setPage(1) } }], onClear: () => { table.setSearch(''); setProviderFilter('') } }}
        filtering={table.filtering || providerFilter !== ''}
        onClearFilters={table.filtering || providerFilter !== '' ? () => { table.setSearch(''); setProviderFilter('') } : undefined}
        pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Depolama bağlantısı sayfaları') }}
        isPending={connections.isPending} error={connections.error} onRetry={() => void connections.refetch()}
        emptyMessage={tx("Henüz depolama bağlantısı yok.")}
        emptyAction={large ? <Link className={buttonVariants()} to={`/tenants/${tenantId}/storage/connections/new`}>{tx("Depolama bağlantısı ekle")}</Link> : undefined} />
    </div>
  </Section>
}
