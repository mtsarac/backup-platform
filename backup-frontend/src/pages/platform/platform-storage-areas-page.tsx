import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { useQueries } from '@tanstack/react-query'
import type { Column, SortState } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { platformKeys } from '@/features/platform/hooks'
import { getAreaWorkspaces } from '@/features/platform/storage/api'
import { useStorageAreas } from '@/features/platform/storage/hooks'
import { WorkspaceMoveDialog } from '@/features/platform/storage/workspace-storage-section'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { PAGE_SIZES, oneOf, pageParam, pageSizeParam, useUrlParams } from '@/features/lists/url-params'

interface AreaWorkspaceRow { id: string; name: string; areaId: string; areaName: string }

export function PlatformStorageAreasPage() {
  useLanguage()
  const large = useLargeScreen()
  const areas = useStorageAreas()
  const items = areas.data?.items ?? []
  const lists = useQueries({
    queries: items.map((area) => ({
      queryKey: platformKeys.areaWorkspaces(area.id),
      queryFn: ({ signal }: { signal: AbortSignal }) => getAreaWorkspaces(area.id, signal),
      staleTime: 0,
    })),
  })
  const [moving, setMoving] = useState<AreaWorkspaceRow | null>(null)
  const { get, update } = useUrlParams()
  const search = get('search')
  const areaFilter = get('area')
  const sortKey = oneOf(get('sort'), ['name', 'areaName'] as const) ?? 'name'
  const sortDirection = get('dir') === 'desc' ? 'desc' as const : 'asc' as const
  const page = pageParam(get('page'))
  const pageSize = pageSizeParam(get('page-size'))
  const rows: AreaWorkspaceRow[] = items.flatMap((area, index) =>
    (lists[index]?.data?.items ?? []).map((workspace) => ({ id: workspace.id, name: workspace.name, areaId: area.id, areaName: area.name })))
  const needle = search.trim().toLocaleLowerCase()
  const filtered = rows.filter((row) =>
    (!areaFilter || row.areaId === areaFilter)
    && (!needle || row.name.toLocaleLowerCase().includes(needle) || row.areaName.toLocaleLowerCase().includes(needle)))
  const sorted = [...filtered].sort((left, right) => {
    const value = String(left[sortKey as keyof AreaWorkspaceRow]).localeCompare(String(right[sortKey as keyof AreaWorkspaceRow]))
    return sortDirection === 'asc' ? value : -value
  })
  const paged = sorted.slice((page - 1) * pageSize, page * pageSize)
  const columns: Column<AreaWorkspaceRow>[] = [
    { key: 'name', header: tx('Çalışma alanı'), sortable: true, wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
    { key: 'areaName', header: tx('Depolama alanı'), sortable: true, wrap: true, render: (row) => row.areaName },
  ]
  const error = areas.error ?? lists.find((list) => list.error)?.error
  const sortState: SortState = {
    key: sortKey, direction: sortDirection, first: { name: 'asc', areaName: 'asc' },
    onChange: (key, direction) => update({ sort: key, dir: direction, page: undefined }),
  }

  if (isForbidden(error)) return <AccessDenied what={platformOnlyMessage()} />

  return <div className="space-y-6">
    <p className="text-sm text-muted-foreground">{tx('Bir depolama alanındaki çalışma alanları. Taşıma, bakım onayıyla çalışma alanını başka bir alana aktarır.')}</p>
    <DataTable caption={tx('Depolama alanı çalışma alanları')} rows={paged} columns={columns} keyExtractor={(row) => row.id} sort={sortState}
      isPending={areas.isPending || lists.some((list) => list.isPending)} isFetching={areas.isFetching || lists.some((list) => list.isFetching)} error={error} onRetry={() => void areas.refetch()}
      rowActions={large ? (row) => <DropdownMenuItem onClick={() => setMoving(row)}>{tx('Taşı')}</DropdownMenuItem> : undefined}
      rowActionsLabel={(row) => row.name}
      filtering={Boolean(search || areaFilter)}
      onClearFilters={() => update({ search: undefined, area: undefined, page: undefined })}
      toolbar={{
        search: { value: search, onChange: (value) => update({ search: value || undefined, page: undefined }), label: tx('Çalışma alanı ara'), placeholder: tx('Ad veya depolama alanı') },
        facets: [{ key: 'area', label: tx('Depolama alanı'), value: areaFilter, options: [{ value: '', label: tx('Tümü') }, ...items.map((area) => ({ value: area.id, label: area.name, count: area.workspaceCount }))], onChange: (value) => update({ area: value || undefined, page: undefined }) }],
      }}
      emptyMessage={tx('Depolama alanında çalışma alanı yok.')}
      noResultsMessage={tx('Aramaya uygun çalışma alanı bulunamadı.')}
      pagination={{
        page, pageSize, totalCount: sorted.length, onPageChange: (next) => update({ page: next > 1 ? next : undefined }), pageSizeOptions: PAGE_SIZES,
        onPageSizeChange: (size) => update({ 'page-size': size === 25 ? undefined : size, page: undefined }),
      }} />
    {moving && <WorkspaceMoveDialog
      workspaceId={moving.id}
      workspaceName={moving.name}
      sourceArea={items.find((area) => area.id === moving.areaId)!}
      areas={items}
      moveId={null}
      onStarted={() => undefined}
      onClose={() => setMoving(null)} />}
  </div>
}
