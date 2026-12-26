import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Disclosure } from '@/components/ui/disclosure'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { TextInput } from '@/components/ui/text-input'
import { ApiError } from '@/lib/api/client'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatNumber } from '@/lib/format'
import type { components } from '@/lib/api/generated'
import type { MountedStorageFolder, StorageArea } from './api'
import { useCreateStorageArea, useMountedStorageFolders, useUpdateStorageArea } from './hooks'

const MAX_NAME_LENGTH = 100

function canonicalRoot(value: string) {
  const trimmed = value.trim().replaceAll('\\', '/')
  return trimmed.length > 1 ? trimmed.replace(/\/+$/, '') : trimmed
}

function nameKey(value: string) {
  return value.trim().replaceAll('İ', 'i').toLowerCase()
}

interface AreaInput {
  name: string
  rootDirectory: string
  reservedGb: string
  mountCheckRequired: boolean
}

function parseGigabytes(value: string): number | null {
  const normalized = value.trim().replace(',', '.')
  if (!/^\d+(\.\d+)?$/.test(normalized)) return null
  const bytes = Math.round(Number(normalized) * 1_000_000_000)
  return Number.isSafeInteger(bytes) ? bytes : null
}

function folderSpaceText(folder: MountedStorageFolder) {
  if (folder.freeBytes != null && folder.totalBytes != null) {
    return tx('{0} boş / {1} toplam', { '0': formatBytes(folder.freeBytes), '1': formatBytes(folder.totalBytes) })
  }
  return tx('Boyut ölçülemedi')
}

function unusableReasonText(reason: string | null | undefined) {
  switch (reason) {
    case 'already_used': return tx('Başka bir depolama alanı tarafından kullanılıyor.')
    case 'overlaps_existing': return tx('Mevcut bir depolama alanıyla çakışıyor.')
    case 'read_only_mount': return tx('Salt okunur olarak bağlı.')
    case 'not_writable': return tx('Yazma izni yok.')
    case 'unreadable': return tx('Okuma izni yok.')
    case 'not_directory': return tx('Klasör değil.')
    case 'not_responding': return tx('Yanıt vermiyor')
    default: return tx('Depolama alanı olarak kullanılamaz.')
  }
}

function validate(input: AreaInput, areas: readonly StorageArea[], current?: StorageArea) {
  const errors: Partial<Record<keyof AreaInput, string>> = {}
  const name = input.name.trim()
  const root = canonicalRoot(input.rootDirectory)
  const others = areas.filter(area => area.id !== current?.id)
  if (!name) errors.name = tx('Bir ad girin.')
  else if (name.length > MAX_NAME_LENGTH || [...name].some(char => char.charCodeAt(0) < 32 || char.charCodeAt(0) === 127)) errors.name = failureMessage('invalid_value', 'storageArea')
  else if (others.some(area => nameKey(area.name) === nameKey(name))) errors.name = failureMessage('name_taken', 'storageArea')

  if (!root) {
    errors.rootDirectory = tx('Bağlı bir klasör seçin.')
  }

  const reserve = input.reservedGb.trim()
  if (reserve && parseGigabytes(reserve) === null) {
    errors.reservedGb = failureMessage('invalid_value', 'storageArea')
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
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<keyof AreaInput, string>>>({})
  const rootLocked = Boolean(area && area.workspaceCount > 0)
  const mountedFolders = useMountedStorageFolders(!rootLocked)
  const create = useCreateStorageArea()
  const update = useUpdateStorageArea(area?.id ?? '')

  const allFolders = mountedFolders.data?.items ?? []
  const isOwnFolder = (folder: MountedStorageFolder) =>
    Boolean(area && (folder.usedByAreaId === area.id || canonicalRoot(folder.path) === canonicalRoot(area.rootDirectory)))
  const selectableFolders = allFolders.filter(folder => folder.usable || (!rootLocked && isOwnFolder(folder)))
  const unusableFolders = allFolders.filter(folder => !folder.usable && !isOwnFolder(folder))
  const selectedFolder = allFolders.find(folder => canonicalRoot(folder.path) === canonicalRoot(rootDirectory))
  const source = selectedFolder?.mountSource ?? (area && canonicalRoot(rootDirectory) === canonicalRoot(area.rootDirectory) ? area.mountSource : null) ?? ''

  function handleSelectFolder(path: string) {
    setRootDirectory(path)
    setFieldErrors(current => ({ ...current, rootDirectory: undefined }))
  }

  function handleMountCheckChange(checked: boolean) {
    setMountCheckRequired(checked)
  }

  function submit() {
    const input: AreaInput = { name, rootDirectory, reservedGb, mountCheckRequired }
    const errors = validate(input, areas, area)
    if (mountCheckRequired && !source) errors.rootDirectory = tx('Bağlı bir klasör seçin.')
    setFieldErrors(errors)
    if (Object.keys(errors).length > 0) return
    const payload: components['schemas']['StorageAreaRequest'] = area ? {
      ...(name.trim() !== area.name ? { name: name.trim() } : {}),
      ...(!rootLocked && canonicalRoot(rootDirectory) !== canonicalRoot(area.rootDirectory) ? { rootDirectory: canonicalRoot(rootDirectory) } : {}),
      ...(reservedGb !== initialReservedGb ? (reservedGb.trim() ? { reservedFreeBytes: parseGigabytes(reservedGb) } : { clearReservedFreeBytes: true }) : {}),
      ...(mountCheckRequired !== area.mountCheckRequired || mountCheckRequired && source !== (area.mountSource ?? '')
        ? { mountCheck: { required: mountCheckRequired, source: mountCheckRequired ? source : null } } : {}),
    } : {
      name: name.trim(),
      rootDirectory: canonicalRoot(rootDirectory),
      reservedFreeBytes: reservedGb.trim() ? parseGigabytes(reservedGb) : null,
      mountCheck: { required: mountCheckRequired, source: mountCheckRequired ? source : null },
    }
    if (area && Object.keys(payload).length === 0) { onClose(); return }
    const mutation = area ? update : create
    mutation.mutate(payload, { onSuccess: onClose })
  }

  return <FormDialog title={area ? tx('Depolama alanını düzenle') : tx('Depolama alanı ekle')}
    description={area ? tx('Alanın adını, ayrılan boş alanını ve kök klasörünü güncelleyin.') : tx('API konteynerine bağlı bir klasörü depolama alanı olarak seçin.')}
    submitLabel={area ? tx('Değişiklikleri kaydet') : tx('Alanı ekle')} pendingLabel={tx('Kaydediliyor…')} pending={create.isPending || update.isPending}
    error={area ? update.error : create.error} errorScope="storageArea" onSubmit={submit} onClose={onClose}>
    <Field label={tx('Alan adı')} required hint={tx('Yöneticilerin göreceği benzersiz ad.')} error={fieldErrors.name}>
      {(control) => <TextInput {...control} value={name} onChange={(event) => setName(event.target.value)} />}
    </Field>
    {rootLocked ? <div className="space-y-1 text-sm">
      <div className="font-medium text-foreground">{tx('Klasör')}</div>
      <code className="block break-words text-sm text-foreground">{area?.rootDirectory}</code>
      <p className="text-xs text-muted-foreground">{tx('Bu alanda çalışma alanı bulunduğu için kök klasör değiştirilemez.')}</p>
    </div> : <div className="space-y-2">
      <SearchablePicker
        label={tx('Klasör')}
        required
        placeholder={tx('Bağlı klasör seçin')}
        value={rootDirectory}
        selectedLabel={rootDirectory || undefined}
        disabled={mountedFolders.isPending || Boolean(mountedFolders.error) || selectableFolders.length === 0}
        error={fieldErrors.rootDirectory}
        options={selectableFolders.map(folder => ({
          value: folder.path,
          label: folder.path,
          description: folderSpaceText(folder),
        }))}
        onChange={handleSelectFolder}
      />
      {mountedFolders.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Bağlı klasörler yükleniyor…')}</p>}
      {mountedFolders.error instanceof ApiError && mountedFolders.error.status === 503
        ? <Notice tone="warning" role="alert" action={<Button type="button" variant="outline" size="sm" onClick={() => void mountedFolders.refetch()}>{tx('Yeniden dene')}</Button>}>
          {tx('Bağlı klasörler okunamadı. API konteynerinin bağlı disk bilgisine erişilemiyor.')}
        </Notice>
        : mountedFolders.error && <ErrorNotice title={tx('Bağlı klasörler alınamadı')} error={mountedFolders.error} onRetry={() => void mountedFolders.refetch()} />}
      {!mountedFolders.isPending && !mountedFolders.error && selectableFolders.length === 0 && (
        <Notice tone="warning">{tx('API konteynerinde kullanılabilecek bağlı bir klasör bulunamadı. Klasörü bağlayıp yeniden deneyin.')}</Notice>
      )}
      {!mountedFolders.isPending && !mountedFolders.error && unusableFolders.length > 0 && (
        <Disclosure title={tx('Kullanılamayan {0} klasör', { '0': String(unusableFolders.length) })}>
          <ul tabIndex={0} className="max-h-32 space-y-1 overflow-y-auto text-xs text-muted-foreground">
            {unusableFolders.map(folder => (
              <li key={folder.path} className="flex flex-wrap items-baseline justify-between gap-x-2 gap-y-0.5 border-b border-border/60 pb-1 last:border-b-0">
                <span className="font-mono text-foreground">{folder.path}</span>
                <span className="tabular-nums">{folderSpaceText(folder)}</span>
                <span className="w-full">{unusableReasonText(folder.unusableReason)}</span>
              </li>
            ))}
          </ul>
        </Disclosure>
      )}
    </div>}
    <Field label={tx('Ayrılan boş alan (GB)')} hint={tx('Boş bırakılırsa birim toplamının yüzde beşi ayrılır.')} error={fieldErrors.reservedGb}>
      {(control) => <TextInput {...control} inputMode="decimal" value={reservedGb} onChange={(event) => setReservedGb(event.target.value)} />}
    </Field>
    <div className="space-y-1">
      <CheckField checked={mountCheckRequired} onChange={(event) => handleMountCheckChange(event.target.checked)} aria-describedby="mount-check-hint" label={tx('Bağlı disk kontrolü')} />
      <p id="mount-check-hint" className="text-sm text-muted-foreground">{tx('Disk bağlı değilse boş klasöre yazmayı engeller.')}</p>
    </div>
    {mountCheckRequired && <div className="space-y-1">
      <div className="text-sm font-medium text-foreground">{tx('Beklenen mount kaynağı')}</div>
      <code className="block break-words text-sm text-muted-foreground">{source || tx('Bağlı klasör seçin')}</code>
    </div>}
  </FormDialog>
}
