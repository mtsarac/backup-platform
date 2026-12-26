import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { TextInput } from '@/components/ui/text-input'
import { FolderPicker } from '@/features/file-browsing/folder-picker'
import { useCreateLocalDisk } from './hooks'
import type { LocalDisk } from './types'

export function AddDiskDialog({ agentId, isWindows, onClose, onCreated }: { agentId: string; isWindows: boolean; onClose: () => void; onCreated?: (disk: LocalDisk) => void }) {
  useLanguage()
  const [name, setName] = useState('')
  const [path, setPath] = useState<string | null>(null)
  const create = useCreateLocalDisk(agentId)
  return <FormDialog title={tx('Yerel disk ekle')} description={tx('Yedeklerin yazılacağı klasörü bu bilgisayarda seçin.')}
    submitLabel={tx('Diski ekle')} pendingLabel={tx('Ekleniyor…')} pending={create.isPending} disabled={!name.trim() || !path}
    error={create.error} onSubmit={() => create.mutate({ name: name.trim(), path }, { onSuccess: (disk) => { onCreated?.(disk); onClose() } })} onClose={onClose}>
    <Field label={tx('Disk adı')} required hint={tx('Listede bu adla görünür.')}>
      {control => <TextInput {...control} required maxLength={200} value={name} onChange={event => setName(event.target.value)} />}
    </Field>
    <FolderPicker agentId={agentId} isWindows={isWindows} requireWritable onPick={setPath} />
  </FormDialog>
}
