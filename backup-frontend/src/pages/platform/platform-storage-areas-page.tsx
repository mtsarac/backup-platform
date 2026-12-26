import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { Column, SortState } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { ProgressBar } from '@/components/data/progress-bar'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { StatusBadge, type StatusBadgeVariant } from '@/components/ui/status-badge'
import { isForbidden } from '@/lib/api/client'
import { failureMessage, platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime, formatGigabytes } from '@/lib/format'
import { platformPaths } from '@/features/platform/paths'
import { linkClass } from '@/components/ui/form-styles'
import { PAGE_SIZES, useUrlParams } from '@/features/lists/url-params'
import { compareNumber, compareText } from '@/features/lists/compare'
import { listRows } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { StorageAreaDialog } from '@/features/platform/storage/area-dialog'
import type { StorageArea, StorageAreaWorkspace } from '@/features/platform/storage/api'
import { useAreaWorkspaces, useDeleteStorageArea, useStorageAreas, useUpdateStorageArea } from '@/features/platform/storage/hooks'
import { WorkspaceMoveDialog } from '@/features/platform/storage/workspace-storage-section'
import { useLargeScreen } from '@/hooks/use-large-screen'

type AreaState = 'available' | 'warning' | 'critical' | 'unreachable' | 'disabled'
type VolumeKind = 'shared' | 'dedicated'

const areaStateNames: Record<AreaState, () => string> = {
  available: () => tx('Erişilebilir'),
  warning: () => tx('Doluluk uyarısı'),
  critical: () => tx('Kritik doluluk'),
  unreachable: () => tx('Kullanılamıyor'),
  disabled: () => tx('Devre dışı'),
}
const stateVariants: Record<AreaState, StatusBadgeVariant> = {
  available: 'success', warning: 'warning', critical: 'error', unreachable: 'error', disabled: 'neutral',
}
const volumeNames: Record<VolumeKind, () => string> = {
  shared: () => tx('Ortak birim'),
  dedicated: () => tx('Ayrı birim'),
}

function areaState(area: StorageArea): AreaState {
  if (!area.enabled) return 'disabled'
  if (!area.capacity.available) return 'unreachable'
  if (area.capacity.status === 'Critical') return 'critical'
  if (area.capacity.status === 'Warning') return 'warning'
  return 'available'
}

function stateLabel(area: StorageArea): string {
  if (areaState(area) === 'unreachable') return area.capacity.unavailableReason === 'probe_timeout' ? tx('Ulaşılamıyor') : tx('Kullanılamıyor')
  return areaStateNames[areaState(area)]()
}

function reasonText(area: StorageArea): string {
  if (areaState(area) !== 'unreachable') return '-'
  switch (area.capacity.unavailableReason) {
    case 'probe_timeout': return tx('Kontrol zaman aşımına uğradı.')
    case 'root_missing': return failureMessage('invalid_path', 'storageArea')
    case 'not_mount': return tx('Klasör mount noktası değil.')
    case 'not_writable': return failureMessage('path_not_writable', 'storageArea')
    case 'unreadable': return failureMessage('invalid_path', 'storageArea')
    case 'mount_source_unknown': return tx('Mount kaynağı belirlenemedi.')
    case 'mount_mismatch': return failureMessage('mount_mismatch', 'storageArea')
    default: return area.capacity.diagnostic === 'out_of_space' ? tx('Disk dolu.') : tx('Bilinmiyor')
  }
}

function lastCheckText(area: StorageArea) {
  return area.lastCheckedAt ? tx('Son kontrol: {0}', { '0': formatDateTime(area.lastCheckedAt) }) : tx('Henüz yanıt vermedi')
}

function reservedText(area: StorageArea) {
  return area.reservedFreeBytes === null ? tx('Otomatik (%5)') : formatGigabytes(area.reservedFreeBytes)
}

function mountText(area: StorageArea) {
  return area.mountCheckRequired ? (area.mountSource ?? tx('Kaynak bilinmiyor')) : tx('Kapalı')
}

function volumeCounts(areas: readonly StorageArea[]) {
  return areas.reduce<Record<string, number>>((counts, area) => {
    counts[area.volumeIdentity] = (counts[area.volumeIdentity] ?? 0) + 1
    return counts
  }, {})
}

const listConfig = {
  search: true,
  filters: { state: ['available', 'warning', 'critical', 'unreachable', 'disabled'], volume: ['shared', 'dedicated'] },
  sort: { first: { name: 'asc', state: 'asc', used: 'desc', workspaces: 'desc' }, default: { key: 'name', dir: 'asc' } },
} as const

function AreaWorkspaces({ areas }: { areas: readonly StorageArea[] }) {
  useLanguage()
  const large = useLargeScreen()
  const { get } = useUrlParams()
  const selectedId = get('area')
  const selected = areas.find(area => area.id === selectedId)
  const workspaces = useAreaWorkspaces(selected?.id ?? '')
  const [moving, setMoving] = useState<{ workspace: StorageAreaWorkspace; source: StorageArea } | null>(null)
  const state = useListState<Record<never, string>, 'name'>({
    search: true,
    sort: { first: { name: 'asc' }, default: { key: 'name', dir: 'asc' } },
    paramPrefix: 'ws-',
  })
  const rows = workspaces.data?.items ?? []
  const listed = listRows(rows, {
    search: state.search,
    searchText: (row) => row.name,
    compare: (left, right) => compareText(left[state.sort.key], right[state.sort.key]),
    dir: state.sort.dir,
    page: state.page,
    pageSize: state.pageSize,
  })
  const columns: Column<(typeof rows)[number]>[] = [
    { key: 'name', header: tx('Çalışma alanı'), sortable: true, wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
  ]
  if (!selected) return <p role="status" className="text-sm text-muted-foreground">{tx('Yükleniyor…')}</p>
  return <div className="space-y-6">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <div className="min-w-0 space-y-1">
        <p className="font-medium">{selected.name}</p>
        <p className="text-sm text-muted-foreground">{tx('Bir depolama alanındaki çalışma alanları. Taşıma, bakım onayıyla çalışma alanını başka bir alana aktarır.')}</p>
      </div>
      <Link to={platformPaths.storageAreas} className={linkClass}>{tx('Alanlara dön')}</Link>
    </div>
    <DataTable exception="no-useful-filter" caption={tx('Depolama alanı çalışma alanları')} rows={listed.rows} columns={columns} keyExtractor={(row) => row.id} sort={sortProps(state)}
      isPending={workspaces.isPending} isFetching={workspaces.isFetching} error={workspaces.error} onRetry={() => void workspaces.refetch()}
      rowActions={large ? (row) => <DropdownMenuItem onClick={() => setMoving({ workspace: row, source: selected })}>{tx('Taşı')}</DropdownMenuItem> : undefined}
      rowActionsLabel={(row) => row.name}
      filtering={state.filtering}
      onClearFilters={state.filtering ? state.clear : undefined}
      toolbar={{
        search: { value: state.search, onChange: state.setSearch, label: tx('Çalışma alanı ara'), placeholder: tx('Çalışma alanı adı') },
      }}
      emptyMessage={tx('Depolama alanında çalışma alanı yok.')}
      noResultsMessage={tx('Aramaya uygun çalışma alanı bulunamadı.')}
      pagination={{
        page: listed.page, pageSize: state.pageSize, totalCount: listed.total, onPageChange: state.setPage, pageSizeOptions: PAGE_SIZES,
        onPageSizeChange: state.setPageSize,
      }} />
    {moving && <WorkspaceMoveDialog
      workspaceId={moving.workspace.id}
      workspaceName={moving.workspace.name}
      sourceArea={moving.source}
      areas={[...areas]}
      moveId={null}
      onStarted={() => undefined}
      onClose={() => setMoving(null)} />}
  </div>
}

export function PlatformStorageAreasPage() {
  useLanguage()
  const large = useLargeScreen()
  const areas = useStorageAreas()
  const items = areas.data?.items ?? []
  const [addOpen, setAddOpen] = useState(false)
  const [editing, setEditing] = useState<StorageArea | null>(null)
  const [confirming, setConfirming] = useState<{ area: StorageArea; action: 'enable' | 'disable' | 'delete' } | null>(null)
  const toggleEnabled = useUpdateStorageArea(confirming?.area.id ?? '')
  const remove = useDeleteStorageArea(confirming?.area.id ?? '')
  const { get, update } = useUrlParams()
  const state = useListState<typeof listConfig.filters, 'name' | 'state' | 'used' | 'workspaces'>(listConfig)
  const selectedAreaId = get('area')
  const counts = volumeCounts(items)
  const listed = listRows(items, {
    search: state.search,
    searchText: (area) => `${area.name}\n${area.rootDirectory}`,
    matches: (area) => (!state.filters.state || areaState(area) === state.filters.state)
      && (!state.filters.volume || ((counts[area.volumeIdentity] ?? 0) > 1 ? 'shared' : 'dedicated') === state.filters.volume),
    compare: (left, right) => {
      if (state.sort.key === 'state') return compareText(stateLabel(left), stateLabel(right))
      if (state.sort.key === 'used') return compareNumber(left.capacity.usedBytes, right.capacity.usedBytes)
      if (state.sort.key === 'workspaces') return compareNumber(left.workspaceCount, right.workspaceCount)
      return compareText(left.name, right.name)
    },
    dir: state.sort.dir,
    tieBreak: (left, right) => compareText(left.name, right.name),
    page: state.page,
    pageSize: state.pageSize,
  })

  if (isForbidden(areas.error)) return <AccessDenied what={platformOnlyMessage()} />

  if (selectedAreaId && (areas.isPending || items.some(area => area.id === selectedAreaId))) return <AreaWorkspaces areas={items} />

  const columns: Column<StorageArea>[] = [
    { key: 'name', header: tx('Ad'), sortable: true, wrap: true, card: 'title', render: (area) => <div className="min-w-0 space-y-1">
      <div className="font-medium">{area.name}</div>
      <div className="text-xs text-muted-foreground">{(counts[area.volumeIdentity] ?? 0) > 1
        ? tx('Ortak birim ({0} alan)', { '0': String(counts[area.volumeIdentity] ?? 0) })
        : tx('Ayrı birim')}</div>
    </div> },
    { key: 'state', header: tx('Durum'), sortable: true, wrap: true, card: 'status', render: (area) => <div className="min-w-0 space-y-1">
      <StatusBadge variant={stateVariants[areaState(area)]}>{stateLabel(area)}</StatusBadge>
      {!area.capacity.available && <div className="text-xs text-muted-foreground">{lastCheckText(area)}</div>}
    </div> },
    { key: 'used', header: tx('Kapasite'), sortable: true, numeric: true, width: '22%', render: (area) => {
      const { totalBytes, usedBytes, status } = area.capacity
      if (totalBytes === null || usedBytes === null) return <div className="space-y-1">
        <div className="text-sm text-muted-foreground">{tx('Kapasite ölçülemedi')}</div>
      </div>
      const percent = totalBytes > 0 ? Math.min(100, (usedBytes / totalBytes) * 100) : 0
      const tone = status === 'Critical' ? 'error' : status === 'Warning' ? 'warning' : 'success'
      return <div className="space-y-1.5">
        <ProgressBar label={tx('{0} doluluk oranı', { '0': area.name })} value={percent} tone={tone}
          valueText={tx('{0} / {1}', { '0': formatBytes(usedBytes), '1': formatBytes(totalBytes) })} />
        <div className="text-sm tabular-nums text-foreground">{formatBytes(usedBytes)} / {formatBytes(totalBytes)}</div>
      </div>
    } },
    { key: 'workspaces', header: tx('Çalışma alanları'), sortable: true, numeric: true, render: (area) => <div className="min-w-0 space-y-1">
      <Link to={`${platformPaths.storageAreas}?area=${encodeURIComponent(area.id)}`}
        aria-label={tx('{0} çalışma alanlarını aç', { '0': area.name })} className={linkClass}>{area.workspaceCount}</Link>
      {area.serving && <div className="text-xs text-muted-foreground">{tx('Hizmet veriyor')}</div>}
    </div> },
    { key: 'reserved', header: tx('Ayrılan'), hiddenByDefault: true, numeric: true, render: reservedText },
    { key: 'root', header: tx('Kök klasör'), hiddenByDefault: true, wrap: true, render: (area) => area.rootDirectory },
    { key: 'mount', header: tx('Mount kontrolü'), hiddenByDefault: true, wrap: true, render: mountText },
    { key: 'reason', header: tx('Neden'), hiddenByDefault: true, wrap: true, render: (area) => reasonText(area) },
  ]
  const details = (area: StorageArea) => [
    ...(area.enabled ? [] : [{ label: tx('Durum'), value: tx('Bu alana yeni çalışma alanı yerleştirilmez ve taşınmaz. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.') }]),
    { label: tx('Ayrılan'), value: reservedText(area) },
    { label: tx('Kök klasör'), value: area.rootDirectory },
    { label: tx('Mount kontrolü'), value: mountText(area) },
    { label: tx('Neden'), value: reasonText(area) },
    { label: tx('Birim kimliği'), value: area.volumeIdentity },
    { label: tx('Son kontrol'), value: formatDateTime(area.lastCheckedAt, tx('Henüz yanıt vermedi')) },
  ]
  const facets: DataTableFacet[] = [
    { key: 'state', label: tx('Durum'), value: state.filters.state,
      options: [{ value: '', label: tx('Tümü') }, ...(Object.keys(areaStateNames) as AreaState[]).map(key => ({ value: key, label: areaStateNames[key]() }))],
      onChange: (value) => state.setFilter('state', value) },
    { key: 'volume', label: tx('Birim'), value: state.filters.volume,
      options: [{ value: '', label: tx('Tümü') }, ...(Object.keys(volumeNames) as VolumeKind[]).map(key => ({ value: key, label: volumeNames[key]() }))],
      onChange: (value) => state.setFilter('volume', value) },
  ]
  const sortState: SortState = sortProps(state)

  return <div className="space-y-6">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <p className="text-sm text-muted-foreground">{tx('Her depolama alanının kapasitesi, durumu ve bağlı çalışma alanları. Ortak birimler tek bütçeyle izlenir.')}</p>
      {large && items.length > 0 && <Button onClick={() => setAddOpen(true)}>{tx('Alan ekle')}</Button>}
    </div>
    <DataTable caption={tx('Depolama alanları')} rows={listed.rows} columns={columns} keyExtractor={(area) => area.id} sort={sortState}
      isPending={areas.isPending} isFetching={areas.isFetching} error={areas.error} onRetry={() => void areas.refetch()}
      toolbar={{
        search: { value: state.search, onChange: state.setSearch, label: tx('Depolama alanı ara'), placeholder: tx('Ad veya kök klasör') },
        facets,
        onClear: state.filtering ? state.clear : undefined,
      }}
      filtering={state.filtering}
      onClearFilters={state.filtering ? state.clear : undefined}
      emptyMessage={tx('Henüz depolama alanı yok. İlk alanı ekleyin.')}
      noResultsMessage={tx('Aramaya uygun depolama alanı bulunamadı.')}
      emptyAction={large ? <Button onClick={() => setAddOpen(true)}>{tx('Alan ekle')}</Button> : undefined}
      rowActions={large ? (area) => <div className="contents">
        <DropdownMenuItem onClick={() => update({ area: area.id })}>{tx('Çalışma alanlarını aç')}</DropdownMenuItem>
        <DropdownMenuItem onClick={() => setEditing(area)}>{tx('Düzenle')}</DropdownMenuItem>
        <DropdownMenuItem onClick={() => setConfirming({ area, action: area.enabled ? 'disable' : 'enable' })}>
          {area.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')}
        </DropdownMenuItem>
        <DropdownMenuItem disabled={area.workspaceCount > 0} onClick={() => setConfirming({ area, action: 'delete' })}>
          {tx('Alanı sil')}
          {area.workspaceCount > 0 && <span className="text-xs text-muted-foreground">{failureMessage('area_has_workspaces')}</span>}
        </DropdownMenuItem>
      </div> : undefined}
      rowActionsLabel={(area) => area.name}
      details={details}
      pagination={{
        page: listed.page, pageSize: state.pageSize, totalCount: listed.total, onPageChange: state.setPage, pageSizeOptions: PAGE_SIZES,
        onPageSizeChange: state.setPageSize,
      }} />
    {addOpen && <StorageAreaDialog areas={items} onClose={() => setAddOpen(false)} />}
    {editing && <StorageAreaDialog areas={items} area={editing} onClose={() => setEditing(null)} />}
    {confirming && <ConfirmDialog open destructive={confirming.action === 'delete'} onClose={() => setConfirming(null)}
      title={confirming.action === 'delete' ? tx('Depolama alanı silinsin mi?') : confirming.action === 'disable' ? tx('Depolama alanı devre dışı bırakılsın mı?') : tx('Depolama alanı etkinleştirilsin mi?')}
      consequence={confirming.action === 'delete' ? {
        what: tx('“{0}” depolama alanı listeden kalkar.', { '0': confirming.area.name }),
        who: tx('Hiçbir çalışma alanı etkilenmez. Klasördeki dosyalar silinmez.'),
        reversible: tx('Hayır. Alan kaydı silinir.'),
      } : confirming.action === 'disable' ? {
        what: tx('“{0}” depolama alanı devre dışı bırakılır.', { '0': confirming.area.name }),
        who: tx('Bu alana yeni çalışma alanı yerleştirilmez ve taşınmaz. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.'),
        reversible: tx('Evet. Alan yeniden etkinleştirilebilir.'),
      } : {
        what: tx('“{0}” depolama alanı etkinleştirilir.', { '0': confirming.area.name }),
        who: tx('Bu alana yeni çalışma alanı yerleştirilebilir ve taşınabilir. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.'),
        reversible: tx('Evet. Alan yeniden devre dışı bırakılabilir.'),
      }}
      confirmLabel={confirming.action === 'delete' ? tx('Alanı sil') : confirming.action === 'disable' ? tx('Devre dışı bırak') : tx('Etkinleştir')}
      pending={toggleEnabled.isPending || remove.isPending}
      error={confirming.action === 'delete' ? remove.error : toggleEnabled.error}
      onConfirm={() => {
        if (confirming.action === 'delete') remove.mutate(undefined, { onSuccess: () => setConfirming(null) })
        else toggleEnabled.mutate({ enabled: confirming.action === 'enable' }, { onSuccess: () => setConfirming(null) })
      }} />}
  </div>
}
