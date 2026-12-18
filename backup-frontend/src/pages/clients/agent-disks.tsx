import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { AddDiskDialog } from '@/features/local-disks/add-disk-dialog'
import { useDeleteLocalDisk, useLocalDisks } from '@/features/local-disks/hooks'
import type { LocalDisk } from '@/features/local-disks/types'
import { formatBytes } from '@/lib/format'
import { useClientTable } from '@/features/lists/use-client-table'

const capacity = (disk: LocalDisk) => {
  switch (disk.capacityStatus) {
    case 'Available': return { variant: 'success' as const, label: tx('Kullanılabilir') }
    case 'Warning': return { variant: 'warning' as const, label: tx('Alan azalıyor') }
    case 'Critical': return { variant: 'error' as const, label: tx('Alan kritik') }
    default: return { variant: 'neutral' as const, label: tx('Ölçülemedi') }
  }
}

export function AgentDisks({ agentId, isWindows }: { agentId: string; isWindows: boolean }) {
  useLanguage()
  const disks = useLocalDisks(agentId)
  const large = useLargeScreen()
  const [adding, setAdding] = useState(false)
  const [removing, setRemoving] = useState<LocalDisk | null>(null)
  const remove = useDeleteLocalDisk(agentId)
  const [capacityFilter, setCapacityFilter] = useState('')
  const allDisks = disks.data ?? []
  const filteredDisks = capacityFilter === 'unmeasured' ? allDisks.filter(disk => !disk.capacityStatus) : capacityFilter ? allDisks.filter(disk => disk.capacityStatus === capacityFilter) : allDisks
  const table = useClientTable<LocalDisk, 'name' | 'path' | 'free' | 'total' | 'capacity'>({
    rows: filteredDisks,
    searchText: disk => `${disk.name} ${disk.path}`,
    sortValue: (disk, key) => key === 'name' ? disk.name : key === 'path' ? disk.path : key === 'free' ? disk.freeBytes : key === 'total' ? disk.totalBytes : disk.capacityStatus ?? '',
    first: { name: 'asc', path: 'asc', free: 'desc', total: 'desc', capacity: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<LocalDisk>[] = [
    { key: 'name', header: tx('Disk adı'), card: 'title', wrap: true, sortable: true, render: disk => disk.name },
    { key: 'path', header: tx('Klasör'), wrap: true, sortable: true, render: disk => <code className="break-words text-sm">{disk.path}</code> },
    { key: 'free', header: tx('Boş alan'), numeric: true, sortable: true, render: disk => disk.freeBytes === null ? tx('Ölçülemedi') : formatBytes(disk.freeBytes) },
    { key: 'total', header: tx('Toplam'), numeric: true, sortable: true, render: disk => disk.totalBytes === null ? tx('Ölçülemedi') : formatBytes(disk.totalBytes) },
    { key: 'capacity', header: tx('Durum'), card: 'status', sortable: true, render: disk => { const state = capacity(disk); return <StatusBadge variant={state.variant}>{state.label}</StatusBadge> } },
  ]
  return <Section title={tx('Yerel diskler')} description={tx('Yedeklerin bu bilgisayarda bir klasöre yazılması için disk ekleyin.')}
    actions={large ? <Button onClick={() => setAdding(true)}>{tx('Disk ekle')}</Button> : undefined} flush>
    <Notice tone="warning">{tx('Bu disk yedekleme bilgisayarının kendisindedir; bilgisayar kaybolursa üzerindeki kopya da kaybolur. Başka bir yerde de kopya tutun.')}</Notice>
    <DataTable rows={table.items} columns={columns} keyExtractor={disk => disk.id} caption={tx('Yerel diskler')}
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'path' | 'free' | 'total' | 'capacity', dir) }}
      toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Disk ara'), placeholder: tx('Disk adı veya klasör') }, facets: [{ key: 'capacity', label: tx('Durum'), value: capacityFilter, options: [{ value: '', label: tx('Tümü') }, { value: 'Available', label: tx('Kullanılabilir') }, { value: 'Warning', label: tx('Alan azalıyor') }, { value: 'Critical', label: tx('Alan kritik') }, { value: 'unmeasured', label: tx('Ölçülemedi') }], onChange: value => { setCapacityFilter(value); table.setPage(1) } }], onClear: () => { table.setSearch(''); setCapacityFilter('') } }}
      filtering={table.filtering || capacityFilter !== ''}
      onClearFilters={table.filtering || capacityFilter !== '' ? () => { table.setSearch(''); setCapacityFilter('') } : undefined}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
      isPending={disks.isPending} error={disks.error} onRetry={() => void disks.refetch()}
      emptyMessage={tx('Bu bilgisayarda henüz yerel disk eklenmedi.')}
      rowActionsLabel={disk => disk.name}
      rowActions={disk => <DropdownMenuItem variant="destructive" onClick={() => { remove.reset(); setRemoving(disk) }}>{tx('Diski kaldır')}</DropdownMenuItem>} />
    {adding && <AddDiskDialog agentId={agentId} isWindows={isWindows} onClose={() => setAdding(false)} />}
    <ConfirmDialog open={removing !== null} onClose={() => setRemoving(null)} title={tx('Yerel disk kaldırılsın mı?')}
      consequence={{
        what: tx('“{0}” diski bu bilgisayardan kaldırılır.', { '0': removing?.name ?? '' }),
        who: tx('Bu diski hedefleyen yedekleme işleri yeni bir hedef seçene kadar çalışamaz.'),
        reversible: tx('Evet. Klasördeki dosyalar silinmez; diski yeniden ekleyebilirsiniz.'),
      }}
      confirmLabel={tx('Diski kaldır')} destructive pending={remove.isPending} error={remove.error}
      onConfirm={() => { if (removing) remove.mutate(removing.id, { onSuccess: () => setRemoving(null) }) }} />
  </Section>
}

