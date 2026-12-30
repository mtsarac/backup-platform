import { useEffect, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Folder, FolderPlus } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { TextInput } from '@/components/ui/text-input'
import { tx, useLanguage } from '@/lib/i18n'
import { createStorageFolder, getStorageFolders, updateTenantConnection } from './api'
import { useTenant } from '@/features/tenancy/use-tenant'
import type { ConnectionView, StorageFolderListing } from './types'

export function StorageFolderPicker({ connection, onConnectionChange }: { connection: ConnectionView; onConnectionChange: (connection: ConnectionView) => void }) {
  useLanguage()
  const { tenantId } = useTenant()
  const [listing, setListing] = useState<StorageFolderListing | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [open, setOpen] = useState(false)
  const [creating, setCreating] = useState(false)
  const [newName, setNewName] = useState('')
  const [createError, setCreateError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)
  const field = ['smb', 'ftp'].includes(connection.providerType) ? 'folder' : 'remoteBaseDirectory'
  const configuredFolder = connection.configuration[field]
  const createFolder = useMutation({ mutationFn: ({ parent, name }: { parent: string; name: string }) => createStorageFolder(tenantId, connection.id, parent, name) })
  const updateFolder = useMutation({ mutationFn: (folder: string) => updateTenantConnection(tenantId, connection.id, {
    configuration: { ...connection.configuration, [field]: folder }
  }) })

  const inUse = connection.replicaCount > 0
  const canEdit = connection.permissions.canEdit && !inUse

  useEffect(() => {
    let active = true
    setError(null)
    getStorageFolders(tenantId, connection.id, '/')
      .then(next => { if (active) setListing(next) })
      .catch(cause => { if (active) setError(cause) })
    return () => { active = false }
  }, [tenantId, connection.id, configuredFolder])

  async function load(folder: string) {
    try {
      setError(null)
      setListing(await getStorageFolders(tenantId, connection.id, folder))
    } catch (cause) { setError(cause) }
  }

  async function submitNewFolder() {
    if (!newName || newName === '.' || newName === '..' || /[\/\u0000-\u001f\u007f-\u009f]/.test(newName)) {
      setCreateError(tx('Yalnızca klasör adı girin; yol ayırıcı kullanılamaz.'))
      return
    }
    try {
      await createFolder.mutateAsync({ parent: listing?.currentFolder ?? '/', name: newName })
      setCreating(false)
      setNewName('')
      setCreateError(null)
      await load(listing?.currentFolder ?? '/')
    } catch {
      setCreateError(tx('Klasör oluşturulamadı. Yazma izni olduğundan emin olun.'))
    }
  }

  async function choose(folder: string) {
    setSaving(true)
    setSaveError(null)
    try {
      const updated = await updateFolder.mutateAsync(folder)
      onConnectionChange(updated)
      setOpen(false)
    } catch {
      setSaveError(tx('Klasör değiştirilemedi. Bu bağlantıda yedekler varsa klasör değiştirilemez.'))
    } finally { setSaving(false) }
  }

  const resolved = connection.configuration[field] || listing?.resolvedBaseDirectory

  return <div className="space-y-3 text-sm">
    <p className="text-foreground">{tx('Yedekler bu klasörün altına yazılır: {0}', { '0': resolved ?? tx('backup-platform') })}</p>
    {inUse && <p className="text-muted-foreground">{tx('Bu bağlantıda yedekler olduğu için klasör değiştirilemez.')}</p>}
    {!connection.permissions.canEdit && <p className="text-muted-foreground">{tx('Klasörü değiştirme izniniz yok.')}</p>}
    <Button type="button" variant="outline" size="sm" disabled={!canEdit || !listing} aria-expanded={open}
      onClick={() => setOpen(value => !value)}>
      {tx('Başka klasör seç')}
    </Button>
    {Boolean(error) && <p role="alert" className="text-error">{tx('Klasörler listelenemedi. Sunucuya erişildiğinden emin olun.')}</p>}
    {saveError && <p role="alert" className="text-error">{saveError}</p>}
    {open && listing && <div role="tree" aria-label={tx('Klasörler')} className="max-h-80 space-y-1 overflow-y-auto rounded-lg border border-border p-2">
      <div className="flex flex-wrap items-center justify-between gap-2 px-1 pb-2">
        <span className="font-medium text-foreground">{listing.currentFolder}</span>
        <Button type="button" size="sm" disabled={saving} onClick={() => void choose(listing.currentFolder)}>{tx('Bu klasörü kullan')}</Button>
      </div>
      {listing.loginFolder && <p className="px-1 text-xs text-muted-foreground">
        {tx('Giriş klasörü: {0}', { '0': listing.loginFolder })}
        {listing.loginFolder !== listing.currentFolder && ' · '}
        {listing.loginFolder !== listing.currentFolder && <Button type="button" variant="link" size="sm" className="h-auto p-0 underline" onClick={() => void load(listing.loginFolder)}>{tx('Aç')}</Button>}
      </p>}
      {listing.entries.map(entry => <div key={entry.path} role="treeitem" aria-expanded={false} className="flex min-h-9 items-center gap-1">
        <Button type="button" variant="ghost" disabled={!entry.canOpen}
          className={!entry.canOpen ? 'min-w-0 flex-1 justify-start gap-2 text-sm font-normal text-muted-foreground opacity-60' : 'min-w-0 flex-1 justify-start gap-2 text-sm font-normal'}
          onClick={() => void load(entry.path)}>
          <Folder aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
          <span className="min-w-0 break-words">{entry.name}</span>
          {entry.path === listing.resolvedBaseDirectory && <span className="text-xs text-muted-foreground">{tx('Şu anki klasör')}</span>}
        </Button>
        <Button type="button" variant="ghost" size="sm" disabled={saving} onClick={() => void choose(entry.path)}>{tx('Seç')}</Button>
      </div>)}
      {listing.entries.length === 0 && <p className="px-1 text-muted-foreground">{tx('Bu klasör boş.')}</p>}
      {listing.truncated && <p className="px-1 text-sm text-muted-foreground">{tx('Liste uzun olduğu için ilk bölüm gösteriliyor.')}</p>}
      <div className="border-t border-border pt-2">
        {!creating ? <Button type="button" variant="ghost" size="sm" onClick={() => { setCreating(true); setCreateError(null) }}>
          <FolderPlus aria-hidden="true" className="size-4" />{tx('Yeni klasör')}
        </Button> : <div className="space-y-2">
          <Field label={tx('Yeni klasör adı')} error={createError ?? undefined} hint={tx('Seçili klasörün içine yeni bir klasör ekler; yol yazmayın.')}>
            {control => <TextInput {...control} maxLength={128} value={newName} onChange={event => { setNewName(event.target.value); setCreateError(null) }}
              onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); void submitNewFolder() } }} />}
          </Field>
          <div className="flex gap-2">
            <Button type="button" size="sm" onClick={() => void submitNewFolder()}>{tx('Yeni klasör')}</Button>
            <Button type="button" variant="ghost" size="sm" onClick={() => { setCreating(false); setNewName(''); setCreateError(null) }}>{tx('Vazgeç')}</Button>
          </div>
        </div>}
      </div>
    </div>}
  </div>
}
