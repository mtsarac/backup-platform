import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { useQueries } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { EmptyState } from '@/components/ui/empty-state'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { platformKeys } from '@/features/platform/hooks'
import { getAreaWorkspaces } from '@/features/platform/storage/api'
import { useStorageAreas } from '@/features/platform/storage/hooks'
import { WorkspaceMoveDialog } from '@/features/platform/storage/workspace-storage-section'
import { useLargeScreen } from '@/hooks/use-large-screen'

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
  const rows: AreaWorkspaceRow[] = items.flatMap((area, index) =>
    (lists[index]?.data?.items ?? []).map((workspace) => ({ id: workspace.id, name: workspace.name, areaId: area.id, areaName: area.name })))
  const columns: Column<AreaWorkspaceRow>[] = [
    { key: 'name', header: tx('Çalışma alanı'), sortable: true, wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
    { key: 'areaName', header: tx('Depolama alanı'), sortable: true, wrap: true, render: (row) => row.areaName },
  ]
  const error = areas.error ?? lists.find((list) => list.error)?.error

  if (isForbidden(error)) return <AccessDenied what={platformOnlyMessage()} />

  return <div className="space-y-6">
    <p className="text-sm text-muted-foreground">{tx('Bir depolama alanındaki çalışma alanları. Taşıma, bakım onayıyla çalışma alanını başka bir alana aktarır.')}</p>
    {rows.length === 0 && !areas.isPending && !lists.some((list) => list.isPending)
      ? <EmptyState title={tx('Depolama alanında çalışma alanı yok')} message={tx('Bir çalışma alanı bir alana bağlandığında burada listelenir.')} />
      : <DataTable caption={tx('Depolama alanı çalışma alanları')} rows={rows} columns={columns} keyExtractor={(row) => row.id}
          isPending={areas.isPending || lists.some((list) => list.isPending)} error={error} onRetry={() => void areas.refetch()}
          rowActions={large ? (row) => <DropdownMenuItem onClick={() => setMoving(row)}>{tx('Taşı')}</DropdownMenuItem> : undefined}
          rowActionsLabel={(row) => row.name}
          emptyMessage={tx('Depolama alanında çalışma alanı yok.')} />}
    {moving && <WorkspaceMoveDialog
      workspaceId={moving.id}
      workspaceName={moving.name}
      sourceArea={items.find((area) => area.id === moving.areaId)!}
      areas={items}
      onClose={() => setMoving(null)} />}
  </div>
}
