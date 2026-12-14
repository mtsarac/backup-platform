import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { FolderPicker } from '@/features/file-browsing/folder-picker'
import { useCreateLocalDisk, useDeleteLocalDisk, useLocalDisks } from '@/features/local-disks/hooks'
import type { LocalDisk } from '@/features/local-disks/types'
import { formatBytes } from '@/lib/format'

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
  const columns: Column<LocalDisk>[] = [
    { key: 'name', header: tx('Disk adı'), card: 'title', wrap: true, render: disk => disk.name },
    { key: 'path', header: tx('Klasör'), wrap: true, render: disk => <code className="break-words text-sm">{disk.path}</code> },
    { key: 'free', header: tx('Boş alan'), numeric: true, render: disk => disk.freeBytes === null ? tx('Ölçülemedi') : formatBytes(disk.freeBytes) },
    { key: 'total', header: tx('Toplam'), numeric: true, render: disk => disk.totalBytes === null ? tx('Ölçülemedi') : formatBytes(disk.totalBytes) },
    { key: 'capacity', header: tx('Durum'), card: 'status', render: disk => { const state = capacity(disk); return <StatusBadge variant={state.variant}>{state.label}</StatusBadge> } },
  ]
  return <Section title={tx('Yerel diskler')} description={tx('Yedeklerin bu bilgisayarda bir klasöre yazılması için disk ekleyin.')}
    actions={large ? <Button onClick={() => setAdding(true)}>{tx('Disk ekle')}</Button> : undefined} flush>
    <Notice tone="warning">{tx('Bu disk yedekleme bilgisayarının kendisindedir; bilgisayar kaybolursa üzerindeki kopya da kaybolur. Başka bir yerde de kopya tutun.')}</Notice>
    <DataTable rows={disks.data ?? []} columns={columns} keyExtractor={disk => disk.id} caption={tx('Yerel diskler')}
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

function AddDiskDialog({ agentId, isWindows, onClose }: { agentId: string; isWindows: boolean; onClose: () => void }) {
  useLanguage()
  const [name, setName] = useState('')
  const [path, setPath] = useState<string | null>(null)
  const create = useCreateLocalDisk(agentId)
  return <FormDialog title={tx('Yerel disk ekle')} description={tx('Yedeklerin yazılacağı klasörü bu bilgisayarda seçin.')}
    submitLabel={tx('Diski ekle')} pendingLabel={tx('Ekleniyor…')} pending={create.isPending} disabled={!name.trim() || !path}
    error={create.error} onSubmit={() => create.mutate({ name: name.trim(), path }, { onSuccess: onClose })} onClose={onClose}>
    <Field label={tx('Disk adı')} required hint={tx('Listede bu adla görünür.')}>
      {control => <TextInput {...control} required maxLength={200} value={name} onChange={event => setName(event.target.value)} />}
    </Field>
    <FolderPicker agentId={agentId} isWindows={isWindows} onPick={setPath} />
  </FormDialog>
}
