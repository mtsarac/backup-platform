import { useState } from 'react'
import { Folder, File as FileIcon, Link2, X } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { formatBytes } from '@/lib/format'
import { foldSearch } from '@/features/lists/fold-search'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { Select, TextInput } from '@/components/ui/text-input'
import { QueryState } from '@/components/data/query-state'
import { useFileBrowse } from './hooks'

export function FileSourcePicker({ agentId, reference, onReferenceChange, selectedPaths: storedPaths, onSelectedChange, error }: {
  agentId: string
  reference: string
  onReferenceChange: (reference: string) => void
  selectedPaths: readonly string[]
  onSelectedChange: (paths: string[]) => void
  error?: string
}) {
  useLanguage()
  const [currentPath, setCurrentPath] = useState('')
  const [search, setSearch] = useState('')
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const listing = useFileBrowse(agentId, { reference, relativePath: currentPath }, Boolean(agentId) && Boolean(reference))
  const rootEntries = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const rootName = rootEntries.find(item => item.relativePath === reference)?.name ?? reference
  const selectedPaths = storedPaths.filter(path => path !== '.')
  const wholeRoot = storedPaths.includes('.')
  const segments = currentPath ? currentPath.split('/') : []
  const needle = foldSearch(search)
  const visible = (listing.data?.entries ?? []).filter(item => needle.length === 0 || foldSearch(item.name ?? '').includes(needle))

  const toggle = (path: string) =>
    onSelectedChange(storedPaths.includes(path) ? storedPaths.filter(item => item !== path) : [...storedPaths, path])
  const pickRoot = (next: string) => {
    setCurrentPath('')
    setSearch('')
    onReferenceChange(next)
    onSelectedChange([])
  }

  return <div className="space-y-3 md:col-span-2">
    <Field id="file-source-root" label={tx('Kaynak klasörü')} error={error}
      hint={tx('Yedekleme bilgisayarında izin verilen klasörlerden birini seçin; tam yol hiçbir zaman gösterilmez.')}>
      {control => <Select {...control} value={reference} disabled={roots.isPending} onChange={event => pickRoot(event.target.value)}>
        <option value="">{tx('Kaynak klasörü seçin')}</option>
        {rootEntries.map(root => <option key={root.relativePath} value={root.relativePath}>{root.name}</option>)}
      </Select>}
    </Field>
    {roots.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Kaynak klasörleri yükleniyor…')}</p>}
    {roots.data?.status === 'failed' && <Notice tone="warning">{tx('Kaynak klasörleri listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}{' '}
      <Button type="button" variant="outline" size="sm" onClick={() => void roots.refetch()}>{tx('Tekrar dene')}</Button></Notice>}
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
      <CheckField label={tx('Klasörün tamamı')} checked={wholeRoot} onChange={() => toggle('.')} />
      <Field id="file-source-search" label={tx('Klasör veya dosya ara')}>
        {control => <TextInput {...control} value={search} onChange={event => setSearch(event.target.value)} />}
      </Field>
      <QueryState isPending={listing.isPending} error={listing.error} onRetry={() => void listing.refetch()}>
        {listing.data?.status === 'failed'
          ? <Notice tone="warning">{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}{' '}
            <Button type="button" variant="outline" size="sm" onClick={() => void listing.refetch()}>{tx('Tekrar dene')}</Button></Notice>
          : <div className="space-y-1">
              {visible.length === 0 && <p className="text-sm text-muted-foreground">{tx('Bu klasörde gösterilecek öğe yok.')}</p>}
              {visible.map(entry => {
                const path = entry.relativePath ?? ''
                const Icon = entry.isSymbolicLink ? Link2 : entry.isDirectory ? Folder : FileIcon
                return <div key={path} className="flex min-h-11 items-center gap-2">
                  <CheckField label={entry.name ?? path} checked={selectedPaths.includes(path)} onChange={() => toggle(path)} />
                  <span className="text-sm text-muted-foreground">{entry.isSymbolicLink ? tx('Bağlantı') : entry.isDirectory ? tx('Klasör') : tx('Dosya')}</span>
                  {!entry.isDirectory && entry.sizeBytes != null && <span className="text-sm text-muted-foreground">{formatBytes(entry.sizeBytes)}</span>}
                  {entry.isDirectory && !entry.isSymbolicLink
                    ? <Button type="button" variant="ghost" size="sm" aria-label={tx('Aç: {0} klasörü', { '0': entry.name ?? path })}
                        onClick={() => { setCurrentPath(path); setSearch('') }}>
                        <Folder aria-hidden="true" />{tx('Aç')}
                      </Button>
                    : <Icon aria-hidden="true" className="size-4 text-muted-foreground" />}
                </div>
              })}
              {listing.data?.truncated && <p className="text-sm text-muted-foreground">{tx('Liste uzun olduğu için ilk bölüm gösteriliyor; arama yalnızca gösterilen öğelerde çalışır.')}</p>}
            </div>}
      </QueryState>
    </>}
    {selectedPaths.length > 0 && <div className="space-y-1">
      <p className="text-sm font-medium text-foreground">{tx('Seçilenler')}</p>
      {selectedPaths.map(path => <div key={path} className="flex min-h-11 items-center gap-2 text-sm">
        <span className="min-w-0 flex-1 break-words">{rootName}/{path}</span>
        <Button type="button" variant="ghost" size="sm" aria-label={tx('Kaldır: {0}', { '0': path })} onClick={() => toggle(path)}>
          <X aria-hidden="true" />{tx('Kaldır')}
        </Button>
      </div>)}
    </div>}
  </div>
}
