import { useEffect, useRef, useState } from 'react'
import { ChevronRight, Folder, FolderPlus } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { TextInput } from '@/components/ui/text-input'
import { QueryState } from '@/components/data/query-state'
import { errorMessage, failureMessage } from '@/lib/api/failure-messages'
import { formatBytes } from '@/lib/format'
import { cn } from '@/lib/utils'
import { joinAbsolutePath } from './folder-path'
import { useCreateFileBrowseDirectory, useFileBrowse } from './hooks'
import type { FileBrowseEntry } from './types'

const rootLabel = (entry: FileBrowseEntry) => entry.name === 'Computer' ? tx('Bilgisayar') : entry.name ?? entry.relativePath ?? ''

function rootSpaceDescription(entry: FileBrowseEntry) {
  if (entry.freeBytes != null && entry.totalBytes != null) {
    return tx('{0} boş / {1} toplam', { '0': formatBytes(entry.freeBytes), '1': formatBytes(entry.totalBytes) })
  }
  return undefined
}

function relativeUnderRoot(path: string, rootPath: string): string | null {
  const root = rootPath.replaceAll('\\', '/').replace(/\/+$/, '') || '/'
  const target = path.replaceAll('\\', '/').replace(/\/+$/, '')
  if (root === '/') return target.startsWith('/') ? target.slice(1) : null
  if (target !== root && !target.startsWith(`${root}/`)) return null
  return target.slice(root.length).replace(/^\/+/, '')
}

export function FolderPicker({ agentId, isWindows, initial, canCreateFolder = false, requireWritable = false, onPick }: {
  agentId: string
  isWindows: boolean
  initial?: string
  canCreateFolder?: boolean
  requireWritable?: boolean
  onPick: (path: string | null) => void
}) {
  useLanguage()
  const [reference, setReference] = useState('')
  const [selected, setSelected] = useState<string | null>(initial ?? null)
  const [selectedRelativePath, setSelectedRelativePath] = useState('')
  const [creating, setCreating] = useState(false)
  const [newFolderName, setNewFolderName] = useState('')
  const [createError, setCreateError] = useState<string | null>(null)
  const [createdPath, setCreatedPath] = useState<string | null>(null)
  const newFolderButton = useRef<HTMLButtonElement>(null)
  const appliedInitial = useRef<string | undefined>(undefined)
  const createDirectory = useCreateFileBrowseDirectory(agentId)
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const rootEntries = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const root = rootEntries.find(entry => entry.relativePath === reference)
  const rootPath = root?.fullPath ?? ''
  const readyPath = requireWritable && root && rootPath && !isWindows
    ? joinAbsolutePath(rootPath, 'var/lib/backup-platform-agent/storage', isWindows) : null

  useEffect(() => {
    if (!readyPath || selected !== null) return
    setSelected(readyPath)
    onPick(readyPath)
  }, [readyPath, selected, onPick])

  useEffect(() => {
    if (createdPath) newFolderButton.current?.focus()
  }, [createdPath])
  useEffect(() => {
    if (!initial || appliedInitial.current === initial || roots.data?.status !== 'completed') return
    const matched = (roots.data.entries ?? [])
      .filter(entry => entry.fullPath)
      .map(entry => ({ entry, relativePath: relativeUnderRoot(initial, entry.fullPath!) }))
      .filter(item => item.relativePath !== null)
      .sort((a, b) => (b.entry.fullPath?.length ?? 0) - (a.entry.fullPath?.length ?? 0))[0]
    if (!matched) return
    appliedInitial.current = initial
    setReference(matched.entry.relativePath ?? '')
    setSelected(initial)
    setSelectedRelativePath(matched.relativePath!)
  }, [initial, roots.data])

  function selectFolder(fullPath: string, relativePath: string) {
    setSelected(fullPath)
    setSelectedRelativePath(relativePath)
    setCreateError(null)
    onPick(fullPath)
  }

  function submitNewFolder() {
    if (!root || !rootPath || createDirectory.isPending) return
    const name = newFolderName.trim()
    if (!name) {
      setCreateError(tx('Bir klasör adı girin.'))
      return
    }
    setCreateError(null)
    createDirectory.mutate(
      { reference: root.relativePath ?? '', relativePath: selectedRelativePath, name },
      {
        onSuccess: (status) => {
          if (status.status !== 'completed') {
            setCreateError(failureMessage(status.errorCode ?? 'unavailable', 'fileBrowse'))
            return
          }
          const created = status.entries?.[0]
          const nextRelative = created?.relativePath ?? (selectedRelativePath ? `${selectedRelativePath}/${name}` : name)
          const nextFull = joinAbsolutePath(rootPath, nextRelative, isWindows)
          setNewFolderName('')
          setCreating(false)
          setCreatedPath(nextFull)
          selectFolder(nextFull, nextRelative)
        },
        onError: (error) => {
          setCreateError(errorMessage(error, 'fileBrowse'))
        },
      },
    )
  }

  return <div className="space-y-3">
    {readyPath && <button type="button" onClick={() => { setSelected(readyPath); setSelectedRelativePath(''); onPick(readyPath) }}
      className={cn('flex w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-sm',
        selected === readyPath ? 'border-primary bg-muted font-medium' : 'border-border hover:bg-muted/50')}>
      <span className="flex items-center gap-2"><Folder aria-hidden="true" className="size-4" />{tx('Hazır klasör')}</span>
      <span className="text-muted-foreground">{root?.freeBytes != null ? tx('{0} boş', { '0': formatBytes(root.freeBytes) }) : undefined}</span>
    </button>}
    <SearchablePicker label={tx(requireWritable ? 'Klasörün bulunduğu kaynak' : 'Disk')} placeholder={tx(requireWritable ? 'Kaynak seçin' : 'Disk seçin')} disabled={roots.isPending || createDirectory.isPending}
      options={rootEntries.map(entry => ({
        value: entry.relativePath ?? '',
        label: rootLabel(entry),
        description: rootSpaceDescription(entry),
      }))}
      value={reference} onChange={value => {
        setReference(value)
        setSelected(readyPath)
        setSelectedRelativePath('')
        onPick(readyPath)
      }} />
    {roots.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Diskler yükleniyor…')}</p>}
    {(roots.error || roots.data?.status === 'failed') && <Notice tone="warning" action={<Button type="button" variant="outline" size="sm" onClick={() => void roots.refetch()}>{tx('Yeniden dene')}</Button>}>{tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>}
    {root && !rootPath && <Notice tone="warning">{tx('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')}</Notice>}
    {root && rootPath && <div role="tree" aria-label={tx('Klasörler')} tabIndex={0} className="max-h-80 overflow-y-auto rounded-lg border border-border p-1">
      <TreeFolder agentId={agentId} isWindows={isWindows} rootPath={rootPath} reference={root.relativePath ?? ''} relativePath="" name={rootLabel(root)} depth={0} selected={selected} requireWritable={requireWritable} canWrite={root.canWrite} onSelect={selectFolder} />
    </div>}
    {root && rootPath && creating && <div className="space-y-2 border-t border-border pt-3">
      <Field label={tx('Yeni klasör adı')} required hint={tx('Seçili klasörün içine yeni bir klasör ekler; yol yazmayın.')} error={createError ?? undefined}>
        {(control) => <TextInput {...control} value={newFolderName} onChange={(event) => { setNewFolderName(event.target.value); setCreateError(null) }}
          onKeyDown={(event) => { if (event.key === 'Enter') { event.preventDefault(); if (!createDirectory.isPending) submitNewFolder() } }} />}
      </Field>
      <div className="flex flex-wrap items-center gap-2">
        <Button type="button" variant="outline" size="sm" disabled={createDirectory.isPending} onClick={submitNewFolder}>
          {createDirectory.isPending ? tx('Oluşturuluyor…') : tx('Klasörü oluştur')}
        </Button>
        <Button type="button" variant="ghost" size="sm" disabled={createDirectory.isPending} onClick={() => { setCreating(false); setNewFolderName(''); setCreateError(null) }}>
          {tx('Vazgeç')}
        </Button>
      </div>
    </div>}
    <div className="flex flex-wrap items-center gap-3">
      <Button type="button" variant="outline" disabled={!selected} onClick={() => onPick(selected)}>{tx('Bu klasörü seç')}</Button>
      {root && rootPath && canCreateFolder && !creating && (
        <Button ref={newFolderButton} type="button" variant="outline" onClick={() => { setCreating(true); setCreateError(null) }}>
          <FolderPlus aria-hidden="true" className="size-4" />
          {tx('Yeni klasör')}
        </Button>
      )}
      {selected && <code className="min-w-0 break-words text-sm text-muted-foreground">{selected}</code>}
    </div>
    {createdPath && <p role="status" className="text-sm text-muted-foreground">{tx('Klasör oluşturuldu: {0}', { '0': createdPath })}</p>}
    {requireWritable && <div className="space-y-1">
      <p className="text-sm text-muted-foreground">{tx('Başka bir klasöre yazmak için yönetici kurulumda izin verir.')}</p>
      <code className="block break-all rounded-md bg-muted px-2 py-1 text-xs text-muted-foreground">--write-roots DIR</code>
    </div>}
  </div>
}

function TreeFolder({ agentId, isWindows, rootPath, reference, relativePath, name, depth, selected, requireWritable, canWrite, onSelect }: {
  agentId: string
  isWindows: boolean
  rootPath: string
  reference: string
  relativePath: string
  name: string
  depth: number
  selected: string | null
  requireWritable: boolean
  canWrite?: boolean
  onSelect: (path: string, relativePath: string) => void
}) {
  useLanguage()
  const [expanded, setExpanded] = useState(false)
  const listing = useFileBrowse(agentId, { reference, relativePath }, expanded)
  const fullPath = joinAbsolutePath(rootPath, relativePath, isWindows)
  const folders = (listing.data?.entries ?? []).filter(entry => entry.isDirectory && !entry.isSymbolicLink)
  const selectable = !requireWritable || canWrite !== false
  const label = relativePath ? tx('Kapat: {0}', { '0': name }) : tx('Kapat: {0} klasörü', { '0': name })
  const open = relativePath ? tx('Aç: {0}', { '0': name }) : tx('Aç: {0} klasörü', { '0': name })
  return <div role="treeitem" aria-expanded={expanded} aria-selected={selected === fullPath}>
    <div className="flex min-h-9 items-center gap-1" style={{ paddingLeft: depth * 16 }}>
      <Button type="button" variant="ghost" size="icon" className="size-7 shrink-0" aria-label={expanded ? label : open} aria-expanded={expanded} onClick={() => setExpanded(value => !value)}>
        <ChevronRight aria-hidden="true" className={cn('size-4 transition-transform', expanded && 'rotate-90')} />
      </Button>
      <Button type="button" variant="ghost" disabled={!selectable} onClick={() => onSelect(fullPath, relativePath)} className={cn('h-auto min-h-9 min-w-0 flex-1 justify-start gap-2 rounded-md px-2 text-left text-sm font-normal', selected === fullPath && 'bg-muted font-medium', !selectable && 'text-muted-foreground opacity-60')}>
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
                relativePath={folder.relativePath ?? ''} name={folder.name ?? folder.relativePath ?? ''} depth={depth + 1} selected={selected} requireWritable={requireWritable} canWrite={folder.canWrite} onSelect={onSelect} />)}
      </QueryState>
    </div>}
  </div>
}
