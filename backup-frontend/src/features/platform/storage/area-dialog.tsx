import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { CheckField } from '@/components/ui/check-field'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { TextInput } from '@/components/ui/text-input'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatNumber } from '@/lib/format'
import type { components } from '@/lib/api/generated'
import type { StorageArea } from './api'
import { useCreateStorageArea, useUpdateStorageArea } from './hooks'

const MAX_NAME_LENGTH = 100
const MAX_ROOT_LENGTH = 1024
const MAX_MOUNT_SOURCE_LENGTH = 512

function canonicalRoot(value: string) {
  const trimmed = value.trim().replaceAll('\\', '/')
  return trimmed.length > 1 ? trimmed.replace(/\/+$/, '') : trimmed
}

function isUnder(path: string, parent: string) {
  return path === parent || path.startsWith(parent === '/' ? '/' : `${parent}/`)
}

function nameKey(value: string) {
  return value.trim().replaceAll('İ', 'i').toLowerCase()
}

interface AreaInput {
  name: string
  rootDirectory: string
  reservedGb: string
  mountCheckRequired: boolean
  mountSource: string
}

function parseGigabytes(value: string): number | null {
  const normalized = value.trim().replace(',', '.')
  if (!/^\d+(\.\d+)?$/.test(normalized)) return null
  const bytes = Math.round(Number(normalized) * 1_000_000_000)
  return Number.isSafeInteger(bytes) ? bytes : null
}

function validate(input: AreaInput, areas: readonly StorageArea[], current?: StorageArea) {
  const errors: Partial<Record<keyof AreaInput, string>> = {}
  const name = input.name.trim()
  const root = canonicalRoot(input.rootDirectory)
  const others = areas.filter(area => area.id !== current?.id)
  if (!name) errors.name = tx('Bir ad girin.')
  else if (name.length > MAX_NAME_LENGTH || [...name].some(char => char.charCodeAt(0) < 32 || char.charCodeAt(0) === 127)) errors.name = failureMessage('invalid_value', 'storageArea')
  else if (others.some(area => nameKey(area.name) === nameKey(name))) errors.name = failureMessage('name_taken', 'storageArea')

  const absolute = root.startsWith('/') || /^[A-Za-z]:\//.test(root)
  if (!root || !absolute || root.length > MAX_ROOT_LENGTH || input.rootDirectory.includes('\0')) {
    errors.rootDirectory = failureMessage('invalid_path', 'storageArea')
  } else if (current && root !== canonicalRoot(current.rootDirectory)) {
    if (current.workspaceCount > 0) errors.rootDirectory = failureMessage('area_has_workspaces')
    else if (others.some(area => canonicalRoot(area.rootDirectory) === root)) errors.rootDirectory = failureMessage('root_taken', 'storageArea')
    else if (others.some(area => isUnder(root, canonicalRoot(area.rootDirectory)) || isUnder(canonicalRoot(area.rootDirectory), root))) errors.rootDirectory = failureMessage('path_overlaps', 'storageArea')
  } else if (!current && others.some(area => canonicalRoot(area.rootDirectory) === root)) {
    errors.rootDirectory = failureMessage('root_taken', 'storageArea')
  } else if (!current && others.some(area => isUnder(root, canonicalRoot(area.rootDirectory)) || isUnder(canonicalRoot(area.rootDirectory), root))) {
    errors.rootDirectory = failureMessage('path_overlaps', 'storageArea')
  }

  const reserve = input.reservedGb.trim()
  if (reserve && parseGigabytes(reserve) === null) {
    errors.reservedGb = failureMessage('invalid_value', 'storageArea')
  }

  if (input.mountCheckRequired) {
    const source = input.mountSource.trim()
    if (!source || source.length > MAX_MOUNT_SOURCE_LENGTH || source.includes('\0')) {
      errors.mountSource = failureMessage('required', 'storageArea')
    }
  }
  return errors
}

export function StorageAreaDialog({ areas, area, onClose }: { areas: readonly StorageArea[]; area?: StorageArea; onClose: () => void }) {
  useLanguage()
  const initialReservedGb = area?.reservedFreeBytes != null ? formatNumber(Math.round(area.reservedFreeBytes / 10_000_000) / 100, 2) : ''
  const [name, setName] = useState(area?.name ?? '')
  const [rootDirectory, setRootDirectory] = useState(area?.rootDirectory ?? '')
  const [reservedGb, setReservedGb] = useState(initialReservedGb)
  const [mountCheckRequired, setMountCheckRequired] = useState(area?.mountCheckRequired ?? false)
  const [mountSource, setMountSource] = useState(area?.mountSource ?? '')
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<keyof AreaInput, string>>>({})
  const create = useCreateStorageArea()
  const update = useUpdateStorageArea(area?.id ?? '')

  function submit() {
    const input: AreaInput = { name, rootDirectory, reservedGb, mountCheckRequired, mountSource }
    const errors = validate(input, areas, area)
    setFieldErrors(errors)
    if (Object.keys(errors).length > 0) return
    const payload: components['schemas']['StorageAreaRequest'] = area ? {
      ...(name.trim() !== area.name ? { name: name.trim() } : {}),
      ...(canonicalRoot(rootDirectory) !== canonicalRoot(area.rootDirectory) ? { rootDirectory: canonicalRoot(rootDirectory) } : {}),
      ...(reservedGb !== initialReservedGb ? (reservedGb.trim() ? { reservedFreeBytes: parseGigabytes(reservedGb) } : { clearReservedFreeBytes: true }) : {}),
      ...(mountCheckRequired !== area.mountCheckRequired || mountCheckRequired && mountSource.trim() !== (area.mountSource ?? '')
        ? { mountCheck: { required: mountCheckRequired, source: mountCheckRequired ? mountSource.trim() : null } } : {}),
    } : {
      name: name.trim(),
      rootDirectory: canonicalRoot(rootDirectory),
      reservedFreeBytes: reservedGb.trim() ? parseGigabytes(reservedGb) : null,
      mountCheck: { required: mountCheckRequired, source: mountCheckRequired ? mountSource.trim() : null },
    }
    if (area && Object.keys(payload).length === 0) { onClose(); return }
    const mutation = area ? update : create
    mutation.mutate(payload, { onSuccess: onClose })
  }

  return <FormDialog title={area ? tx('Depolama alanını düzenle') : tx('Depolama alanı ekle')}
    description={area ? tx('Alanın adını, ayrılan boş alanını ve kök klasörünü güncelleyin.') : tx('API konteynerinde zaten bulunan bir klasörü depolama alanı olarak kaydedin.')}
    submitLabel={area ? tx('Değişiklikleri kaydet') : tx('Alanı ekle')} pendingLabel={tx('Kaydediliyor…')} pending={create.isPending || update.isPending}
    error={area ? update.error : create.error} errorScope="storageArea" onSubmit={submit} onClose={onClose}>
    <Field label={tx('Alan adı')} required hint={tx('Yöneticilerin göreceği benzersiz ad.')} error={fieldErrors.name}>
      {(control) => <TextInput {...control} value={name} onChange={(event) => setName(event.target.value)} />}
    </Field>
    <Field label={tx('Kök klasör')} required hint={tx('API konteynerinde bağlı mutlak klasör yolu.')} error={fieldErrors.rootDirectory}>
      {(control) => <TextInput {...control} value={rootDirectory} onChange={(event) => setRootDirectory(event.target.value)} />}
    </Field>
    <Field label={tx('Ayrılan boş alan (GB)')} hint={tx('Boş bırakılırsa birim toplamının yüzde beşi ayrılır.')} error={fieldErrors.reservedGb}>
      {(control) => <TextInput {...control} inputMode="decimal" value={reservedGb} onChange={(event) => setReservedGb(event.target.value)} />}
    </Field>
    <div className="space-y-1">
      <CheckField checked={mountCheckRequired} onChange={(event) => setMountCheckRequired(event.target.checked)} aria-describedby="mount-check-hint" label={tx('Bağlı disk kontrolü')} />
      <p id="mount-check-hint" className="text-sm text-muted-foreground">{tx('Disk bağlı değilse boş klasöre yazmayı engeller.')}</p>
    </div>
    {mountCheckRequired && <Field label={tx('Beklenen mount kaynağı')} required hint={tx('Klasörün mount kaynağı ile birebir eşleşmelidir.')} error={fieldErrors.mountSource}>
      {(control) => <TextInput {...control} value={mountSource} onChange={(event) => setMountSource(event.target.value)} />}
    </Field>}
  </FormDialog>
}
