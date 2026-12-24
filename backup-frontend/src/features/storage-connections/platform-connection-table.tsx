import { tx, useLanguage, currentLocale } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import type { ReactNode } from 'react'
import type { Column, SortState } from '@/components/data/data-list'
import { DataTable, type DataTablePagination, type DataTableToolbar } from '@/components/data/data-table'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { RelativeTime } from '@/components/data/relative-time'
import { Badge } from '@/components/ui/badge'
import { platformPaths } from '@/features/platform/paths'
import { linkClass } from '@/components/ui/form-styles'
import { ConnectionActions } from './connection-actions'
import { connectionDisplayName } from './labels'
import { ConnectionState, LastTest, SecretStatus } from './connection-parts'
import type { ConnectionOps } from './hooks'
import type { ConnectionView, ProviderDescriptor } from './types'
import { formatBytes } from '@/lib/format'
import { statusLabel } from '@/lib/status'
import { useState } from 'react'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { TechnicalDetailsPanel } from '@/components/ui/technical-details-panel'

export function PlatformConnectionTable({ rows, providers, ops, showTenant, emptyMessage, sort, toolbar, isPending, error, onRetry, onClearFilters, emptyAction, pagination }: {
  rows: readonly ConnectionView[]; providers: readonly ProviderDescriptor[]; ops: ConnectionOps; showTenant: boolean; emptyMessage: string; sort?: SortState; toolbar?: DataTableToolbar
  isPending?: boolean; error?: unknown; onRetry?: () => void; onClearFilters?: () => void; emptyAction?: ReactNode; pagination?: DataTablePagination
}) {
  useLanguage()
  const large = useLargeScreen()
  const [detailsRow, setDetailsRow] = useState<ConnectionView | null>(null)
  const name: Column<ConnectionView> = { key: 'name', card: 'title', header: tx('Bağlantı'), sortable: true, wrap: true, render: (row) => <div className="flex flex-wrap items-center gap-1.5"><span className="font-medium text-foreground">{connectionDisplayName(row)}</span>{row.isDefault && <Badge tone="accent">{tx("Varsayılan")}</Badge>}</div> }
  const enabled: Column<ConnectionView> = { key: 'enabled', card: 'status', header: tx('Durum'), sortable: true, wrap: true, render: (row) => <ConnectionState connection={row} /> }
  const provider: Column<ConnectionView> = { key: 'provider', header: showTenant ? tx('Depolama sağlayıcısı') : tx('Tür'), sortable: true, wrap: true, hideBelowWide: true, render: (row) => tx(row.providerDisplayName) }
  const lastTest: Column<ConnectionView> = { key: 'lastTest', header: tx('Son test'), wrap: true, hideBelowWide: true, render: (row) => <LastTest test={row.lastTest} /> }
  const size: Column<ConnectionView> = { key: 'size', header: tx('Saklanan veri'), hideBelowWide: true, render: (row) => <span title={row.storedBytes.toLocaleString(currentLocale())}>{formatBytes(row.storedBytes)}</span> }
  const ownership: Column<ConnectionView> = { key: 'ownership', header: tx('Sahiplik'), sortable: true, hideBelowWide: true, hiddenByDefault: !showTenant, render: (row) => <StatusBadge domain="ownership" status={row.ownership}>{row.ownership === 'PlatformManaged' ? tx('Platform') : tx('Müşteri')}</StatusBadge> }
  const createdAt: Column<ConnectionView> = { key: 'createdAt', header: tx('Oluşturulma'), sortable: true, hideBelowWide: true, hiddenByDefault: !showTenant, render: (row) => <RelativeTime value={row.createdAt} /> }
  const secret: Column<ConnectionView> = { key: 'secret', card: 'hidden', header: tx('Kimlik bilgisi'), wrap: true, hideBelowWide: true, hiddenByDefault: !showTenant, render: (row) => <SecretStatus connection={row} /> }
  const columns: Column<ConnectionView>[] = [
    ...(showTenant
      ? [name, enabled, { key: 'tenant', header: tx('Çalışma alanı'), sortable: true, wrap: true, render: (row: ConnectionView) => <Link className={linkClass} to={platformPaths.tenant(row.tenantId)}>{row.tenantName ?? tx('Çalışma alanı')}</Link> }, provider, ownership, lastTest, size]
      : [name, provider, enabled, size, lastTest, ownership]),
    createdAt,
    secret,
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (row: ConnectionView) =>
      <ConnectionActions menu connection={row} descriptor={providers.find((provider) => provider.providerType === row.providerType)} ops={ops}
        extraItems={<DropdownMenuItem onClick={() => setDetailsRow(row)}>{tx('Teknik ayrıntılar')}</DropdownMenuItem>} /> }] : []),
  ]
  const details = (row: ConnectionView) => [
    { label: tx("Bağlantı kimliği"), value: row.id },
    { label: tx("Kota kapsamı"), value: row.quotaScope },
    { label: tx("Replica"), value: `${row.replicaCount.toLocaleString(currentLocale())} ${tx("Replica")}` },
    { label: tx("Tam boyut (bayt)"), value: row.storedBytes.toLocaleString(currentLocale()) },
    { label: tx("Sahiplik"), value: statusLabel('ownership', row.ownership) },
  ]
  return <>
    <DataTable caption={tx("Depolama hedefleri")} rows={rows} columns={columns} sort={sort} toolbar={toolbar} keyExtractor={(row) => row.id} emptyMessage={emptyMessage} isPending={isPending} error={error} onRetry={onRetry} onClearFilters={onClearFilters} emptyAction={emptyAction} pagination={pagination}
      details={!large ? details : undefined} />
    <TechnicalDetailsPanel open={detailsRow !== null} onOpenChange={open => { if (!open) setDetailsRow(null) }} items={detailsRow ? details(detailsRow) : []} />
  </>
}
