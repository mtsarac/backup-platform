import { useState } from 'react'
import { ChevronRight, File as FileIcon, Folder, Link2, X } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Notice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { QueryState } from '@/components/data/query-state'
import { cn } from '@/lib/utils'
import { browseFailureMessage } from './browse-error'
import { useFileBrowse } from './hooks'
import type { FileBrowseEntry } from './types'

const rootLabel = (entry: FileBrowseEntry) => entry.name === 'Computer' ? tx('Bilgisayar') : entry.name ?? entry.relativePath ?? ''
const escapeLiteral = (path: string) => path.replace(/[\\*?[\]]/g, '\\$&')

export function FileTreePicker({ agentId, reference, onReferenceChange, selectedPaths, onSelectedChange, excludes = [], onExcludesChange, error }: {
  agentId: string
  reference: string
  onReferenceChange: (reference: string) => void
  selectedPaths: readonly string[]
  onSelectedChange: (paths: string[]) => void
  excludes?: readonly string[]
  onExcludesChange?: (excludes: string[]) => void
  error?: string
}) {
  useLanguage()
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const rootEntries = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const labels = rootEntries.map(rootLabel)
  const duplicateLabels = new Set(labels.filter((label, index) => labels.indexOf(label) !== index))
  const options = rootEntries.map((entry, index) => ({
    value: entry.relativePath ?? '',
    label: labels[index]!,
    ...(duplicateLabels.has(labels[index]!) ? { description: entry.relativePath ?? undefined } : {}),
  }))
  const root = rootEntries.find(entry => entry.relativePath === reference)
  const toggle = (path: string) =>
    onSelectedChange(selectedPaths.includes(path) ? selectedPaths.filter(item => item !== path) : [...selectedPaths, path])
  const toggleExclude = (path: string, file = false) => {
    if (!onExcludesChange) return
    const pattern = file ? escapeLiteral(path) : `${escapeLiteral(path)}/**`
    const included = excludes.includes(pattern)
    onExcludesChange(included ? excludes.filter(item => item !== pattern) : [...excludes, pattern])
    if (!included) onSelectedChange(selectedPaths.filter(item => item !== path && !item.startsWith(`${path}/`)))
  }
  const advanced = [
    { label: tx('Geçici dosyalar'), patterns: ['**/*.tmp', '**/~$*'] },
    { label: tx('Önbellekler'), patterns: ['**/.cache/**'] },
    { label: 'node_modules', patterns: ['**/node_modules/**'] },
  ]
  const [advancedOpen, setAdvancedOpen] = useState(false)
  const toggleAdvanced = (patterns: readonly string[]) => {
    if (!onExcludesChange) return
    const allOn = patterns.every(pattern => excludes.includes(pattern))
    const remaining = excludes.filter(item => !patterns.includes(item))
    onExcludesChange(allOn ? remaining : [...remaining, ...patterns.filter(pattern => !excludes.includes(pattern))])
  }
  return <div className="space-y-3 md:col-span-2">
    <SearchablePicker label={tx('Kaynak klasörü')} placeholder={tx('Kaynak seçin')} disabled={roots.isPending}
      options={options}
      value={reference} onChange={onReferenceChange} />
    {error && <p role="alert" className="text-sm text-error">{error}</p>}
    {excludes.some(pattern => pattern.includes('\\')) && <Notice tone="warning">{tx('Bu hariç tutmalar eski yedekleme programlarında işin başarısız olmasına neden olur. Yedekleme programını güncelleyin.')}</Notice>}
    {roots.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Kaynaklar yükleniyor…')}</p>}
    {roots.data?.status === 'failed' && <Notice tone="warning">{browseFailureMessage(roots.data?.errorCode)}</Notice>}
    {root && <>
      <CheckField label={tx('Klasörün tamamı')} checked={selectedPaths.includes('.')} onChange={() => toggle('.')} />
      <div role="tree" aria-label={tx('Dosya ve klasörler')} className="max-h-96 overflow-y-auto rounded-lg border border-border p-1">
        <TreeEntry agentId={agentId} reference={reference} relativePath="" name={rootLabel(root)} depth={0} selected={selectedPaths}
          excludes={excludes} exclusionsEnabled={Boolean(onExcludesChange)} onToggle={toggle} onExcludeToggle={toggleExclude} />
      </div>
    </>}
    {selectedPaths.length > 0 && <div className="space-y-1">
      <p className="text-sm font-medium text-foreground">{tx('Seçilenler')}</p>
      {selectedPaths.map(path => {
        const label = path === '.' ? tx('Klasörün tamamı') : path
        const excludedCount = path === '.' ? 0 : excludes.filter(item => (item.endsWith('/**') ? item.slice(0, -3).replace(/\\(.)/g, '$1') : item).startsWith(`${path}/`)).length
        const summary = excludedCount > 0 ? `${label}, ${tx('{0} alt klasör hariç', { '0': String(excludedCount) })}` : label
        return <div key={path} className="flex min-h-11 items-center gap-2 text-sm">
          <span className="min-w-0 flex-1 break-words">{summary}</span>
          <Button type="button" variant="ghost" size="sm" aria-label={tx('Kaldır: {0}', { '0': label })} onClick={() => toggle(path)}>
            <X aria-hidden="true" />{tx('Kaldır')}
          </Button>
        </div>
      })}
    </div>}
    {onExcludesChange && <>
      <Button type="button" variant="ghost" size="sm" aria-expanded={advancedOpen} onClick={() => setAdvancedOpen(value => !value)}>{tx('Gelişmiş')}</Button>
      {advancedOpen && <fieldset className="space-y-2 rounded-lg border border-border p-3">
        <legend className="text-sm font-medium text-foreground">{tx('Hazır hariç tutma seçenekleri')}</legend>
        {advanced.map(choice => <CheckField key={choice.label} label={choice.label}
          checked={choice.patterns.every(pattern => excludes.includes(pattern))} onChange={() => toggleAdvanced(choice.patterns)} />)}
      </fieldset>}
    </>}
  </div>
}

function TreeEntry({ agentId, reference, relativePath, name, depth, selected, excludes, exclusionsEnabled, onToggle, onExcludeToggle }: {
  agentId: string
  reference: string
  relativePath: string
  name: string
  depth: number
  selected: readonly string[]
  excludes: readonly string[]
  exclusionsEnabled: boolean
  onToggle: (path: string) => void
  onExcludeToggle: (path: string, file?: boolean) => void
}) {
  useLanguage()
  const [expanded, setExpanded] = useState(false)
  const listing = useFileBrowse(agentId, { reference, relativePath }, expanded)
  const path = relativePath || '.'
  const label = relativePath ? name : tx('{0} klasörü', { '0': name })
  const parentSelected = relativePath !== '' && selected.some(item => item === '.' || relativePath.startsWith(`${item}/`))
  const pattern = `${escapeLiteral(path)}/**`
  const excluded = relativePath !== '' && (excludes.includes(pattern) || excludes.some(item => item.endsWith('/**') && path.startsWith(item.slice(0, -3).replace(/\\(.)/g, '$1') + '/')))
  const showExclusion = exclusionsEnabled && parentSelected && relativePath !== ''
  const childrenExclusions = exclusionsEnabled && (relativePath === '' || selected.includes(relativePath) || showExclusion)
  return <div role="treeitem" aria-expanded={expanded} aria-selected={selected.includes(path)}>
    <div className="flex min-h-9 items-center gap-1" style={{ paddingLeft: depth * 16 }}>
      <Button type="button" variant="ghost" size="icon" className="size-7 shrink-0" aria-label={expanded ? tx('Kapat: {0}', { '0': label }) : tx('Aç: {0}', { '0': label })} aria-expanded={expanded} onClick={() => setExpanded(value => !value)}>
        <ChevronRight aria-hidden="true" className={cn('size-4 transition-transform', expanded && 'rotate-90')} />
      </Button>
      <CheckField className={cn('min-w-0 flex-1 rounded-md px-2 text-sm font-normal', selected.includes(path) && 'bg-muted font-medium')}
        label={<span className="flex min-w-0 items-center gap-2"><Folder aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" /><span className="min-w-0 break-words">{name}</span></span>}
        checked={selected.includes(path)} onChange={() => onToggle(path)} />
      {showExclusion && <CheckField className="min-w-0 rounded-md px-2 text-sm font-normal" aria-label={tx('{0} hariç', { '0': name })} label={<span className="min-w-0 break-words">{name}</span>}
        checked={excluded} onChange={() => onExcludeToggle(path)} />}
      {showExclusion && excluded && <span className="text-xs text-destructive">{tx('hariç')}</span>}
    </div>
    {expanded && <div role="group" className="space-y-0.5">
      <QueryState isPending={listing.isPending} error={listing.error} onRetry={() => void listing.refetch()}>
        {listing.data?.status === 'failed'
          ? <Notice tone="warning">{browseFailureMessage(listing.data?.errorCode)}</Notice>
          : (listing.data?.entries ?? []).length === 0
            ? <p className="py-1 text-sm text-muted-foreground" style={{ paddingLeft: (depth + 1) * 16 }}>{tx('Bu klasör boş.')}</p>
            : <>
              {(listing.data?.entries ?? []).filter(entry => !excluded || !entry.relativePath?.startsWith(`${path}/`)).map(entry => entry.isDirectory && !entry.isSymbolicLink
                ? <TreeEntry key={entry.relativePath} agentId={agentId} reference={reference} relativePath={entry.relativePath ?? ''} name={entry.name ?? entry.relativePath ?? ''} depth={depth + 1}
                    selected={selected} excludes={excludes} exclusionsEnabled={childrenExclusions} onToggle={onToggle} onExcludeToggle={onExcludeToggle} />
                : <FileRow key={entry.relativePath} entry={entry} depth={depth + 1} selected={selected}
                    excluded={excludes.includes(escapeLiteral(entry.relativePath ?? '')) || excluded} exclusionsEnabled={childrenExclusions}
                    onToggle={onToggle} onExcludeToggle={onExcludeToggle} />)}
              {listing.data?.truncated && <p className="text-sm text-muted-foreground" style={{ paddingLeft: (depth + 1) * 16 }}>{tx('Liste uzun olduğu için ilk bölüm gösteriliyor.')}</p>}
            </>}
      </QueryState>
    </div>}
  </div>
}

function FileRow({ entry, depth, selected, excluded, exclusionsEnabled, onToggle, onExcludeToggle }: {
  entry: FileBrowseEntry; depth: number; selected: readonly string[]; excluded: boolean; exclusionsEnabled: boolean
  onToggle: (path: string) => void; onExcludeToggle: (path: string, file?: boolean) => void
}) {
  useLanguage()
  const path = entry.relativePath ?? ''
  const Icon = entry.isSymbolicLink ? Link2 : FileIcon
  return <div role="treeitem" aria-selected={selected.includes(path)} className="flex min-h-9 items-center gap-1" style={{ paddingLeft: depth * 16 }}>
    <span className="size-7 shrink-0" aria-hidden="true" />
    <CheckField className="min-w-0 flex-1 rounded-md px-2 text-sm font-normal" checked={selected.includes(path)} onChange={() => onToggle(path)}
      label={<span className="flex min-w-0 items-center gap-2"><Icon aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" /><span className="min-w-0 break-words">{entry.name ?? path}</span>{entry.isSymbolicLink && <span className="text-muted-foreground">{tx('Bağlantı')}</span>}</span>} />
    {exclusionsEnabled && !entry.isSymbolicLink && <CheckField className="min-w-0 rounded-md px-2 text-sm font-normal" aria-label={tx('{0} hariç', { '0': entry.name ?? path })}
      label={<span className="min-w-0 break-words">{entry.name ?? path}</span>} checked={excluded} onChange={() => onExcludeToggle(path, true)} />}
  </div>
}
