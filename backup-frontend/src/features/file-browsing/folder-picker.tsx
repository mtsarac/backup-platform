import { useEffect, useState } from 'react'
import { Folder } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { Select } from '@/components/ui/text-input'
import { QueryState } from '@/components/data/query-state'
import { joinAbsolutePath, rootAbsolutePath } from './folder-path'
import { useFileBrowse } from './hooks'


export function FolderPicker({ agentId, isWindows, onPick }: {
  agentId: string
  isWindows: boolean
  onPick: (path: string | null) => void
}) {
  useLanguage()
  const [reference, setReference] = useState('')
  const [currentPath, setCurrentPath] = useState('')
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const listing = useFileBrowse(agentId, { reference, relativePath: currentPath }, Boolean(agentId) && Boolean(reference))
  const rootEntries = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const rootName = rootEntries.find(item => item.relativePath === reference)?.name ?? reference
  const rootAbsolute = rootAbsolutePath(reference, isWindows)
  const absolute = rootAbsolute === null ? null : joinAbsolutePath(rootAbsolute, currentPath, isWindows)
  const segments = currentPath ? currentPath.split('/') : []
  const folders = (listing.data?.entries ?? []).filter(item => item.isDirectory && !item.isSymbolicLink)

  useEffect(() => { onPick(absolute) }, [absolute, onPick])

  return <div className="space-y-3">
    <Field id="disk-folder-root" label={tx('Klasörün bulunduğu kaynak')}>
      {control => <Select {...control} value={reference} disabled={roots.isPending} onChange={event => { setReference(event.target.value); setCurrentPath('') }}>
        <option value="">{tx('Kaynak seçin')}</option>
        {rootEntries.map(root => <option key={root.relativePath} value={root.relativePath ?? ''}>{root.name}</option>)}
      </Select>}
    </Field>
    {roots.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Kaynaklar yükleniyor…')}</p>}
    {roots.data?.status === 'failed' && <Notice tone="warning">{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>}
    {reference && rootAbsolute === null && <Notice tone="warning">{tx('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')}</Notice>}
    {reference && <>
      <nav aria-label={tx('Konum')} className="flex flex-wrap items-center gap-1 text-sm">
        <Button type="button" variant="ghost" size="sm" onClick={() => setCurrentPath('')}>{rootName}</Button>
        {segments.map((segment, index) => {
          const prefix = segments.slice(0, index + 1).join('/')
          return <span key={prefix} className="flex items-center gap-1">
            <span aria-hidden="true" className="text-muted-foreground">/</span>
            <Button type="button" variant="ghost" size="sm" onClick={() => setCurrentPath(prefix)}>{segment}</Button>
          </span>
        })}
      </nav>
      <QueryState isPending={listing.isPending} error={listing.error} onRetry={() => void listing.refetch()}>
        {listing.data?.status === 'failed'
          ? <Notice tone="warning">{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>
          : <div className="space-y-1">
              {folders.length === 0 && <p className="text-sm text-muted-foreground">{tx('Bu klasörde alt klasör yok.')}</p>}
              {folders.map(folder => <div key={folder.relativePath} className="flex min-h-11 items-center gap-2">
                <Folder aria-hidden="true" className="size-4 text-muted-foreground" />
                <span className="min-w-0 flex-1 break-words text-sm">{folder.name}</span>
                <Button type="button" variant="ghost" size="sm" onClick={() => setCurrentPath(folder.relativePath ?? '')}>{tx('Aç')}</Button>
              </div>)}
            </div>}
      </QueryState>
      <div className="flex flex-wrap items-center gap-3">
        <Button type="button" variant="outline" disabled={absolute === null} onClick={() => onPick(absolute)}>{tx('Bu klasörü seç')}</Button>
        {absolute && <code className="min-w-0 break-words text-sm text-muted-foreground">{absolute}</code>}
      </div>
    </>}
  </div>
}
