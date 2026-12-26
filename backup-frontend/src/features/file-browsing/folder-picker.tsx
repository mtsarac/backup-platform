import { useState } from 'react'
import { ChevronRight, Folder } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Notice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { QueryState } from '@/components/data/query-state'
import { cn } from '@/lib/utils'
import { joinAbsolutePath } from './folder-path'
import { useFileBrowse } from './hooks'
import type { FileBrowseEntry } from './types'

const rootLabel = (entry: FileBrowseEntry) => entry.name === 'Computer' ? tx('Bilgisayar') : entry.name ?? entry.relativePath ?? ''

export function FolderPicker({ agentId, isWindows, initial, onPick }: {
  agentId: string
  isWindows: boolean
  initial?: string
  onPick: (path: string | null) => void
}) {
  useLanguage()
  const [reference, setReference] = useState('')
  const [selected, setSelected] = useState<string | null>(initial ?? null)
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const rootEntries = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const root = rootEntries.find(entry => entry.relativePath === reference)
  const rootPath = root?.fullPath ?? ''
  return <div className="space-y-3">
    <SearchablePicker label={tx('Klasörün bulunduğu kaynak')} placeholder={tx('Kaynak seçin')} disabled={roots.isPending}
      options={rootEntries.map(entry => ({ value: entry.relativePath ?? '', label: rootLabel(entry) }))}
      value={reference} onChange={value => { setReference(value); setSelected(null); onPick(null) }} />
    {roots.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Kaynaklar yükleniyor…')}</p>}
    {(roots.error || roots.data?.status === 'failed') && <Notice tone="warning" action={<Button type="button" variant="outline" size="sm" onClick={() => void roots.refetch()}>{tx('Yeniden dene')}</Button>}>{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>}
    {root && !rootPath && <Notice tone="warning">{tx('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')}</Notice>}
    {root && rootPath && <div role="tree" aria-label={tx('Klasörler')} className="max-h-80 overflow-y-auto rounded-lg border border-border p-1">
      <TreeFolder agentId={agentId} isWindows={isWindows} rootPath={rootPath} reference={root.relativePath ?? ''} relativePath="" name={rootLabel(root)} depth={0} selected={selected} onSelect={path => { setSelected(path); onPick(path) }} />
    </div>}
    <div className="flex flex-wrap items-center gap-3">
      <Button type="button" variant="outline" disabled={!selected} onClick={() => onPick(selected)}>{tx('Bu klasörü seç')}</Button>
      {selected && <code className="min-w-0 break-words text-sm text-muted-foreground">{selected}</code>}
    </div>
  </div>
}

function TreeFolder({ agentId, isWindows, rootPath, reference, relativePath, name, depth, selected, onSelect }: {
  agentId: string
  isWindows: boolean
  rootPath: string
  reference: string
  relativePath: string
  name: string
  depth: number
  selected: string | null
  onSelect: (path: string) => void
}) {
  useLanguage()
  const [expanded, setExpanded] = useState(false)
  const listing = useFileBrowse(agentId, { reference, relativePath }, expanded)
  const fullPath = joinAbsolutePath(rootPath, relativePath, isWindows)
  const folders = (listing.data?.entries ?? []).filter(entry => entry.isDirectory && !entry.isSymbolicLink)
  const label = relativePath ? tx('Kapat: {0}', { '0': name }) : tx('Kapat: {0} klasörü', { '0': name })
  const open = relativePath ? tx('Aç: {0}', { '0': name }) : tx('Aç: {0} klasörü', { '0': name })
  return <div role="treeitem" aria-expanded={expanded} aria-selected={selected === fullPath}>
    <div className="flex min-h-9 items-center gap-1" style={{ paddingLeft: depth * 16 }}>
      <Button type="button" variant="ghost" size="icon" className="size-7 shrink-0" aria-label={expanded ? label : open} aria-expanded={expanded} onClick={() => setExpanded(value => !value)}>
        <ChevronRight aria-hidden="true" className={cn('size-4 transition-transform', expanded && 'rotate-90')} />
      </Button>
      <Button type="button" variant="ghost" onClick={() => onSelect(fullPath)} className={cn('h-auto min-h-9 min-w-0 flex-1 justify-start gap-2 rounded-md px-2 text-left text-sm font-normal', selected === fullPath && 'bg-muted font-medium')}>
        <Folder aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
        <span className="min-w-0 break-words">{name}</span>
      </Button>
    </div>
    {expanded && <div role="group" className="space-y-0.5">
      <QueryState isPending={listing.isPending} error={listing.error} onRetry={() => void listing.refetch()}>
        {listing.data?.status === 'failed'
          ? <Notice tone="warning">{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>
          : folders.length === 0
            ? <p className="py-1 text-sm text-muted-foreground" style={{ paddingLeft: (depth + 1) * 16 }}>{tx('Bu klasörde alt klasör yok.')}</p>
            : folders.map(folder => <TreeFolder key={folder.relativePath} agentId={agentId} isWindows={isWindows} rootPath={rootPath} reference={reference}
                relativePath={folder.relativePath ?? ''} name={folder.name ?? folder.relativePath ?? ''} depth={depth + 1} selected={selected} onSelect={onSelect} />)}
      </QueryState>
    </div>}
  </div>
}
