import { useEffect, useMemo, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { ChevronRight, Download, File, Folder } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { formatBytes, formatDateTime } from '@/lib/format'
import { ApiError } from '@/lib/api/client'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { EmptyState } from '@/components/ui/empty-state'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { SearchInput } from '@/components/ui/search-input'
import { Skeleton } from '@/components/ui/skeleton'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { TooltipText } from '@/components/ui/tooltip-text'
import { Pagination } from '@/components/data/pagination'
import { getDownloadStatus, listBackupFiles, prepareSelectionDownload } from './api'
import { hasCentralBackupReplica, isCoveredBySelectedAncestor, pathSegments, selectedTotalSizeBytes } from './backup-files'
import { DownloadFlowStatus } from './download-flow-status'
import { useDownloadFlow } from './use-download-flow'
import type { BackupArtifact, BackupFileEntry } from './types'

const DEFAULT_PAGE_SIZE = 100
const PAGE_SIZE_OPTIONS = [25, 50, 100, 200] as const
const SKELETON_ROWS = 5
const EMPTY_PATHS: readonly string[] = []

interface BackupFileBrowserProps {
  tenantId: string
  artifact: BackupArtifact
  mode: 'download' | 'select'
  selectedPaths?: readonly string[]
  onSelectedPathsChange?: (paths: string[]) => void
  onDownloadWholeBackup?: () => void
  onBrowseUnavailable?: (unavailable: boolean) => void
}

const PERMANENT_BROWSE_CODES = new Set([
  'backup_too_large_to_browse',
  'archive_damaged',
  'replica_unavailable',
  'key_unavailable',
  'not_a_file_backup',
  'artifact_not_found',
])

function isPermanentBrowseError(error: unknown) {
  return error instanceof ApiError && PERMANENT_BROWSE_CODES.has(error.code ?? '')
}

function entryFolder(entry: BackupFileEntry) {
  return entry.path.slice(0, Math.max(0, entry.path.length - entry.name.length)).replace(/\/$/, '')
}

function FolderBreadcrumb({ path, onNavigate }: { path: string; onNavigate: (next: string) => void }) {
  useLanguage()
  const segments = pathSegments(path)
  return (
    <nav aria-label={tx('Klasör yolu')} className="min-w-0">
      <ol className="flex flex-wrap items-center gap-1 text-sm text-muted-foreground">
        <li className="flex min-w-0 items-center gap-1">
          {segments.length === 0
            ? <span aria-current="page" className="font-medium text-foreground">{tx('Yedek')}</span>
            : <Button type="button" variant="link" size="sm" className="h-auto min-h-0 px-1 py-0.5 text-muted-foreground hover:text-foreground" onClick={() => onNavigate('')}>{tx('Yedek')}</Button>}
        </li>
        {segments.map((segment, index) => {
          const last = index === segments.length - 1
          return (
            <li key={segment.path} className="flex min-w-0 items-center gap-1">
              <ChevronRight aria-hidden="true" className="size-3.5 shrink-0" />
              {last
                ? <span aria-current="page" className="break-all font-medium text-foreground">{segment.label}</span>
                : <Button type="button" variant="link" size="sm" className="h-auto min-h-0 px-1 py-0.5 text-muted-foreground hover:text-foreground" onClick={() => onNavigate(segment.path)}>{segment.label}</Button>}
            </li>
          )
        })}
      </ol>
    </nav>
  )
}

export function BackupFileBrowser({
  tenantId,
  artifact,
  mode,
  selectedPaths: controlledPaths,
  onSelectedPathsChange,
  onDownloadWholeBackup,
  onBrowseUnavailable,
}: BackupFileBrowserProps) {
  useLanguage()
  const large = useLargeScreen()
  const [path, setPath] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(DEFAULT_PAGE_SIZE)
  const [internalPaths, setInternalPaths] = useState<string[]>([])
  const [sizeByPath, setSizeByPath] = useState<Record<string, number>>({})
  const [announcement, setAnnouncement] = useState('')
  const pendingPathsRef = useRef<readonly string[]>([])
  const listRef = useRef<HTMLDivElement>(null)

  const selectedPaths = mode === 'select' ? (controlledPaths ?? EMPTY_PATHS) : internalPaths
  const centralReplica = hasCentralBackupReplica(artifact)
  const browseEnabled = artifact.state === 'Available' && centralReplica

  const query = useQuery({
    queryKey: ['tenant', tenantId, 'backup-artifacts', 'files', artifact.id, path, search, page, pageSize],
    queryFn: ({ signal }) => listBackupFiles(tenantId, artifact.id, { path, search: search || null, page, pageSize }, signal),
    enabled: browseEnabled,
    placeholderData: previous => previous,
  })
  useEffect(() => {
    if (!browseEnabled) return
    if (query.data) onBrowseUnavailable?.(false)
    else if (query.error && isPermanentBrowseError(query.error)) onBrowseUnavailable?.(true)
  }, [browseEnabled, query.data, query.error, onBrowseUnavailable])

  const flow = useDownloadFlow({
    active: mode === 'download' && browseEnabled,
    prepare: () => prepareSelectionDownload(tenantId, artifact.id, pendingPathsRef.current),
    fetchStatus: (sessionId, signal) => getDownloadStatus(tenantId, artifact.id, sessionId, signal),
    statusKey: sessionId => ['tenant', tenantId, 'backup-artifacts', 'file-download-status', artifact.id, sessionId],
  })

  const entries = useMemo(() => query.data?.items ?? [], [query.data])
  const totalCount = query.data?.totalCount ?? 0
  const skippedEntries = query.data?.skippedEntries ?? 0
  const selectedSet = new Set(selectedPaths)
  const knownSizes = useMemo(() => {
    const sizes: Record<string, number> = {}
    for (const entry of entries) sizes[entry.path] = entry.sizeBytes
    return { ...sizes, ...sizeByPath }
  }, [entries, sizeByPath])
  const totalSelectedBytes = useMemo(() => selectedTotalSizeBytes(selectedPaths, knownSizes), [selectedPaths, knownSizes])

  const showCheckboxes = mode === 'select' || large
  const pagePaths: string[] = []
  let selectedOnPage = 0
  const pageEntries: { entry: BackupFileEntry; covered: boolean }[] = []
  for (const entry of entries) {
    const covered = selectedSet.size > 0 && isCoveredBySelectedAncestor(entry.path, selectedSet)
    if (!covered) pagePaths.push(entry.path)
    if (covered || selectedSet.has(entry.path)) selectedOnPage += 1
    pageEntries.push({ entry, covered })
  }
  const allPageSelected = entries.length > 0 && selectedOnPage === entries.length
  const somePageSelected = selectedOnPage > 0 && !allPageSelected

  function updateSelection(nextPaths: string[], nextSizes: Record<string, number>) {
    setSizeByPath(nextSizes)
    if (mode === 'select') onSelectedPathsChange?.(nextPaths)
    else setInternalPaths(nextPaths)
    if (nextPaths.length === 0) {
      setAnnouncement(tx('Seçim temizlendi.'))
      return
    }
    const bytes = selectedTotalSizeBytes(nextPaths, nextSizes)
    setAnnouncement(bytes !== null
      ? tx('{0} öğe seçildi, {1}', { '0': nextPaths.length, '1': formatBytes(bytes) })
      : tx('{0} öğe seçildi', { '0': nextPaths.length }))
  }

  function toggleEntry(entry: BackupFileEntry) {
    const nextSizes = { ...sizeByPath, [entry.path]: entry.sizeBytes }
    const nextPaths = selectedSet.has(entry.path)
      ? selectedPaths.filter(item => item !== entry.path)
      : [...selectedPaths, entry.path]
    updateSelection(nextPaths, nextSizes)
  }

  function togglePageSelection() {
    const nextSizes = { ...sizeByPath }
    for (const entry of entries) nextSizes[entry.path] = entry.sizeBytes
    const nextPaths = allPageSelected
      ? selectedPaths.filter(item => !pagePaths.includes(item))
      : [...new Set([...selectedPaths, ...pagePaths])]
    updateSelection(nextPaths, nextSizes)
  }

  function clearSelection() {
    updateSelection([], {})
    listRef.current?.focus()
  }

  function navigateTo(nextPath: string) {
    setPath(nextPath)
    setSearch('')
    setPage(1)
    setAnnouncement(tx('{0} klasörü açıldı', { '0': nextPath || tx('Yedek') }))
    listRef.current?.focus()
  }

  function startPathsDownload(pathsToDownload: readonly string[]) {
    if (pathsToDownload.length === 0) return
    pendingPathsRef.current = pathsToDownload
    void flow.start()
  }

  if (artifact.state !== 'Available') {
    return <Notice tone="info">{tx('Bu yedek şu anda dosya görüntüleme için kullanılamıyor.')}</Notice>
  }

  if (!centralReplica) {
    return (
      <Notice
        tone="info"
        action={mode === 'download' && onDownloadWholeBackup
          ? <Button type="button" variant="outline" size="sm" onClick={onDownloadWholeBackup}>{tx('Tüm yedeği indir')}</Button>
          : undefined}
      >
        {tx('Tek tek dosyalar yalnızca merkezi depolamadaki yedeklerde görüntülenebilir.')}
      </Notice>
    )
  }

  const selectionSummary = totalSelectedBytes !== null
    ? tx('{0} öğe seçildi, {1}', { '0': selectedPaths.length, '1': formatBytes(totalSelectedBytes) })
    : tx('{0} öğe seçildi', { '0': selectedPaths.length })

  return (
    <div ref={listRef} role="region" aria-label={tx('Yedek dosyaları')} tabIndex={-1} className="space-y-4 outline-none focus-visible:ring-2 focus-visible:ring-foreground">
      <p role="status" aria-live="polite" className="sr-only">{announcement}</p>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <FolderBreadcrumb path={path} onNavigate={navigateTo} />
        <SearchInput
          className="w-full sm:w-64"
          value={search}
          onCommit={next => { setSearch(next); setPage(1) }}
          label={tx('Bu klasörde ara')}
          placeholder={tx('Bu klasörde ara')}
        />
      </div>

      {skippedEntries > 0 && (
        <Notice tone="warning">
          {tx('Adı veya klasör derinliği sınırı aşan ya da bağlantı olan {0} öğe bu listede gösterilmiyor ve klasör indirmelerine dahil edilmez.', { '0': skippedEntries })}
        </Notice>
      )}

      {showCheckboxes && selectedPaths.length > 0 && (
        <Card as="div" tone="subtle" padding="none" role="region" aria-label={tx('Seçilen öğeler')} className="flex flex-wrap items-center gap-3 px-3 py-2 text-sm">
          <span className="font-medium text-foreground">{selectionSummary}</span>
          {mode === 'download' && (
            <Button type="button" size="sm" disabled={flow.busy} onClick={() => startPathsDownload(selectedPaths)}>
              {flow.pending || flow.state === 'Preparing' ? tx('İndirme hazırlanıyor…') : tx('İndir')}
            </Button>
          )}
          <Button type="button" variant="ghost" size="sm" onClick={clearSelection}>{tx('Seçimi temizle')}</Button>
        </Card>
      )}

      {mode === 'download' && (
        <DownloadFlowStatus
          flow={flow}
          scope="fileBackup"
          onRetry={!flow.busy && selectedPaths.length > 0 ? () => void flow.start() : undefined}
        />
      )}

      {query.isPending ? (
        <Card role="status" aria-label={tx('Yedek dosyaları listesi')} className="space-y-3 p-5">
          {Array.from({ length: SKELETON_ROWS }, (_, index) => <Skeleton key={index} className="h-6 w-full" />)}
          <span className="sr-only">{tx('Yükleniyor…')}</span>
        </Card>
      ) : query.error ? (
        <ErrorNotice
          error={query.error}
          scope="fileBackup"
          onRetry={() => void query.refetch()}
          control={!isPermanentBrowseError(query.error)
            ? <Button type="button" variant="outline" size="sm" onClick={() => void query.refetch()}>{tx('Tekrar dene')}</Button>
            : undefined}
        />
      ) : entries.length === 0 ? (
        <Card padding="none">
          <EmptyState
            message={search ? tx('Aramanızla eşleşen dosya veya klasör bulunamadı.') : tx('Bu klasörde dosya yok.')}
            onClearFilters={search ? () => { setSearch(''); setPage(1) } : undefined}
          />
        </Card>
      ) : (
        <div aria-busy={query.isFetching || undefined} className="space-y-4">
          {query.isFetching && <p role="status" className="sr-only">{tx('Güncelleniyor…')}</p>}
          <Card padding="none" className="overflow-x-auto">
            <Table aria-label={tx('Yedek dosyaları listesi')} className="table-fixed">
              <TableHeader>
                <TableRow className="hover:bg-transparent">
                  {showCheckboxes && (
                    <TableHead className="h-control w-[calc(var(--control-target)+1.5rem)]">
                      <Checkbox
                        aria-label={tx('Bu sayfadaki tüm öğeleri seç')}
                        checked={allPageSelected}
                        indeterminate={somePageSelected}
                        disabled={pagePaths.length === 0}
                        onCheckedChange={togglePageSelection}
                      />
                    </TableHead>
                  )}
                  <TableHead className="h-control">{tx('Ad')}</TableHead>
                  <TableHead className="h-control w-28 text-right">{tx('Boyut')}</TableHead>
                  <TableHead className="hidden h-control w-44 sm:table-cell">{tx('Değiştirilme')}</TableHead>
                  {mode === 'download' && (
                    <TableHead className="h-control w-14 text-right">
                      <span className="sr-only">{tx('İşlemler')}</span>
                    </TableHead>
                  )}
                </TableRow>
              </TableHeader>
              <TableBody>
                {pageEntries.map(({ entry, covered }) => {
                  const folder = search ? entryFolder(entry) : ''
                  const checked = covered || selectedSet.has(entry.path)
                  return (
                    <TableRow key={entry.path} className="h-control">
                      {showCheckboxes && (
                        <TableCell className="h-control px-3 py-1.5 align-middle">
                          <Checkbox
                            aria-label={folder ? (entry.isFolder ? tx('{0} ({1}) klasörünü seç', { '0': entry.name, '1': folder }) : tx('{0} ({1}) dosyasını seç', { '0': entry.name, '1': folder })) : entry.isFolder ? tx('{0} klasörünü seç', { '0': entry.name }) : tx('{0} dosyasını seç', { '0': entry.name })}
                            checked={checked}
                            disabled={covered}
                            onCheckedChange={() => toggleEntry(entry)}
                          />
                        </TableCell>
                      )}
                      <TableCell className="h-control overflow-hidden px-3 py-1.5 align-middle">
                        <div className="flex min-w-0 items-center gap-2">
                          {entry.isFolder
                            ? <Folder aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
                            : <File aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />}
                          <span className="sr-only">{entry.isFolder ? tx('Klasör') : tx('Dosya')}</span>
                          {entry.isFolder ? (
                            <Button
                              type="button"
                              variant="link"
                              aria-label={folder ? tx('{0} ({1}) klasörünü aç', { '0': entry.name, '1': folder }) : undefined}
                              className="h-auto min-h-0 max-w-full justify-start px-0 py-0 text-left font-medium text-foreground"
                              onClick={() => navigateTo(entry.path)}
                            >
                              <TooltipText text={entry.name} className="truncate">{entry.name}</TooltipText>
                            </Button>
                          ) : (
                            <TooltipText text={entry.name} className="min-w-0 truncate text-foreground">{entry.name}</TooltipText>
                          )}
                          {folder && <TooltipText text={folder} className="min-w-0 truncate text-xs text-muted-foreground">{folder}</TooltipText>}
                        </div>
                      </TableCell>
                      <TableCell className="h-control whitespace-nowrap px-3 py-1.5 text-right align-middle tabular-nums text-muted-foreground">
                        {formatBytes(entry.sizeBytes)}
                      </TableCell>
                      <TableCell className="hidden h-control whitespace-nowrap px-3 py-1.5 align-middle text-muted-foreground sm:table-cell">
                        {formatDateTime(entry.modifiedUtc)}
                      </TableCell>
                      {mode === 'download' && (
                        <TableCell className="h-control whitespace-nowrap px-2 py-0 text-right align-middle">
                          {!entry.isFolder && (
                            <Button
                              type="button"
                              variant="ghost"
                              size="icon"
                              disabled={flow.busy}
                              aria-label={folder ? tx('{0} ({1}) dosyasını indir', { '0': entry.name, '1': folder }) : tx('{0} dosyasını indir', { '0': entry.name })}
                              onClick={() => startPathsDownload([entry.path])}
                            >
                              <Download aria-hidden="true" className="size-4" />
                            </Button>
                          )}
                        </TableCell>
                      )}
                    </TableRow>
                  )
                })}
              </TableBody>
            </Table>
          </Card>

          {totalCount > pageSize && (
            <Pagination
              page={page}
              pageSize={pageSize}
              totalCount={totalCount}
              onPageChange={next => setPage(next)}
              pageSizeOptions={PAGE_SIZE_OPTIONS}
              onPageSizeChange={next => { setPageSize(next); setPage(1) }}
              disabled={query.isFetching}
              label={tx('Dosya sayfaları')}
            />
          )}
        </div>
      )}
    </div>
  )
}
