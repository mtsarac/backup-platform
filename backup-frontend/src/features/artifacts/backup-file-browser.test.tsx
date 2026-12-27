import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import { changeLanguage } from '@/lib/i18n/runtime'
import { ApiError } from '@/lib/api/client'
import type { BackupArtifact, BackupFileListResult } from './types'
import { getDownloadStatus, listBackupFiles, prepareSelectionDownload } from './api'
import { BackupFileBrowser } from './backup-file-browser'

vi.mock('./api', () => ({
  listBackupFiles: vi.fn(),
  prepareSelectionDownload: vi.fn(),
  getDownloadStatus: vi.fn(),
}))

function makeArtifact(provider = 'central'): BackupArtifact {
  return {
    id: 'artifact-1',
    jobId: 'job-1',
    runId: 'run-1',
    attemptId: 'attempt-1',
    backupType: 'Full',
    state: 'Available',
    sizeBytes: 12_000,
    sourceChecksum: 'abc',
    artifactChecksum: 'abc',
    checksumAlgorithm: 'SHA-256',
    createdAt: '2026-12-26T10:00:00Z',
    acceptedAt: '2026-12-26T10:01:00Z',
    retentionExpiresAt: null,
    retentionPinnedAt: null,
    deleteAfter: null,
    deleteReason: null,
    cancelDeleteAllowed: false,
    replicas: [
      {
        id: 'replica-1',
        storageProvider: provider,
        storageTarget: provider === 'central' ? 'Central' : 'S3 Bucket',
        key: 'backups/1.bpe',
        sizeBytes: 12_000,
        checksum: 'abc',
        checksumAlgorithm: 'SHA-256',
        verificationState: 'Verified',
        verificationMethod: 'Readback',
        createdAt: '2026-12-26T10:00:00Z',
        verifiedAt: '2026-12-26T10:01:00Z',
        status: 'Available',
        usable: true,
        deleteAttempts: 0,
        deletionExecutor: 'Backend',
        waitingForAgent: false,
      },
    ],
  }
}

const rootListing: BackupFileListResult = {
  path: '',
  items: [
    { name: 'docs', path: 'docs', isFolder: true, sizeBytes: 4096, modifiedUtc: '2026-12-26T10:00:00Z' },
    { name: 'rapor.txt', path: 'rapor.txt', isFolder: false, sizeBytes: 1024, modifiedUtc: '2026-12-26T10:05:00Z' },
  ],
  page: 1,
  pageSize: 100,
  totalCount: 2,
  skippedEntries: 0,
}

function mount(props: Partial<Parameters<typeof BackupFileBrowser>[0]> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const artifact = props.artifact ?? makeArtifact()
  return render(
    <QueryClientProvider client={client}>
      <BackupFileBrowser
        tenantId="tenant-a"
        artifact={artifact}
        mode="download"
        {...props}
      />
    </QueryClientProvider>,
  )
}

beforeEach(async () => {
  setViewport(true)
  await changeLanguage('tr')
  vi.mocked(listBackupFiles).mockResolvedValue(rootListing)
  vi.mocked(getDownloadStatus).mockResolvedValue({ sessionId: 'session-1', state: 'Ready', failureCode: null, transferredBytes: 0 })
})

afterEach(async () => {
  cleanup()
  vi.restoreAllMocks()
  vi.resetAllMocks()
  await changeLanguage('tr')
  setViewport(true)
})

describe('BackupFileBrowser', () => {
  it('lists folders and files, navigates via folder click and breadcrumb without touching the URL', async () => {
    vi.mocked(listBackupFiles)
      .mockResolvedValueOnce(rootListing)
      .mockResolvedValueOnce({
        path: 'docs',
        items: [{ name: 'Raporlar', path: 'docs/Raporlar', isFolder: true, sizeBytes: 2048, modifiedUtc: '2026-12-26T10:00:00Z' }],
        page: 1,
        pageSize: 100,
        totalCount: 1,
        skippedEntries: 0,
      })
      .mockResolvedValueOnce(rootListing)

    const initialHref = window.location.href
    const { container } = mount()

    expect(await screen.findByRole('button', { name: 'docs' })).toBeInTheDocument()
    expect(screen.getByText('rapor.txt')).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])

    fireEvent.click(screen.getByRole('button', { name: 'docs' }))
    expect(await screen.findByRole('button', { name: 'Raporlar' })).toBeInTheDocument()
    expect(window.location.href).toBe(initialHref)

    const nav = screen.getByRole('navigation', { name: 'Klasör yolu' })
    fireEvent.click(within(nav).getByRole('button', { name: 'Yedek' }))
    expect(await screen.findByText('rapor.txt')).toBeInTheDocument()
    expect(window.location.href).toBe(initialHref)
  })

  it('shows empty folder state when a folder has no items', async () => {
    vi.mocked(listBackupFiles).mockResolvedValue({ path: 'empty', items: [], page: 1, pageSize: 100, totalCount: 0, skippedEntries: 0 })
    mount()
    expect(await screen.findByText('Bu klasörde dosya yok.')).toBeInTheDocument()
  })

  it('shows search without a result state and clears search', async () => {
    vi.mocked(listBackupFiles)
      .mockResolvedValueOnce(rootListing)
      .mockResolvedValueOnce({ path: '', items: [], page: 1, pageSize: 100, totalCount: 0, skippedEntries: 0 })
      .mockResolvedValueOnce(rootListing)

    mount()
    await screen.findByText('rapor.txt')

    const input = screen.getByRole('searchbox', { name: 'Bu klasörde ara' })
    fireEvent.change(input, { target: { value: 'missing' } })
    fireEvent.keyDown(input, { key: 'Enter' })

    expect(await screen.findByText('Aramanızla eşleşen dosya veya klasör bulunamadı.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByText('rapor.txt')).toBeInTheDocument()
  })

  const errorCodes = [
    'path_not_found',
    'invalid_path',
    'selection_too_large',
    'replica_unavailable',
    'key_unavailable',
    'integrity_mismatch',
    'archive_damaged',
    'backup_too_large_to_browse',
    'storage_moving',
    'not_a_file_backup',
    'download_unavailable',
  ] as const

  it.each(errorCodes)('renders a plain message for error code %s in Turkish and English', async (code) => {
    vi.mocked(listBackupFiles).mockRejectedValue(new ApiError(409, { error: code }))

    await changeLanguage('tr')
    mount()
    const trAlert = await screen.findByRole('alert')
    expect(trAlert.textContent).not.toContain('Beklenmeyen bir sorun oluştu')
    expect(trAlert.textContent).not.toContain(code)

    cleanup()
    await changeLanguage('en')
    mount()
    const enAlert = await screen.findByRole('alert')
    expect(enAlert.textContent).not.toContain('An unexpected problem occurred')
    expect(enAlert.textContent).not.toContain(code)
  })

  it('keeps selection and total size across pages and downloads selected paths', async () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    vi.mocked(listBackupFiles)
      .mockResolvedValueOnce({
        path: '',
        items: [{ name: 'a.txt', path: 'a.txt', isFolder: false, sizeBytes: 1024 * 1024, modifiedUtc: '2026-12-26T10:00:00Z' }],
        page: 1,
        pageSize: 100,
        totalCount: 150,
        skippedEntries: 0,
      })
      .mockResolvedValueOnce({
        path: '',
        items: [{ name: 'b.txt', path: 'b.txt', isFolder: false, sizeBytes: 2 * 1024 * 1024, modifiedUtc: '2026-12-26T10:00:00Z' }],
        page: 2,
        pageSize: 100,
        totalCount: 150,
        skippedEntries: 0,
      })
    vi.mocked(prepareSelectionDownload).mockResolvedValue({
      sessionId: 'session-1',
      downloadUrl: '/api/tenants/tenant-a/backup-artifacts/artifact-1/downloads/session-1/content',
      filename: 'backup.zip',
      checksum: 'sha',
      sizeBytes: 3 * 1024 * 1024,
      decrypted: true,
      direct: false,
      fileCount: 2,
    })

    mount()
    fireEvent.click(await screen.findByRole('checkbox', { name: 'a.txt dosyasını seç' }))
    const region = screen.getByRole('region', { name: 'Seçilen öğeler' })
    expect(within(region).getByText(/1 öğe seçildi/)).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(/1 öğe seçildi/)

    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    fireEvent.click(await screen.findByRole('checkbox', { name: 'b.txt dosyasını seç' }))
    expect(within(screen.getByRole('region', { name: 'Seçilen öğeler' })).getByText(/2 öğe seçildi/)).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(/2 öğe seçildi/)

    fireEvent.click(screen.getByRole('button', { name: 'İndir' }))
    await waitFor(() => expect(click).toHaveBeenCalledOnce())
    expect(prepareSelectionDownload).toHaveBeenCalledWith('tenant-a', 'artifact-1', ['a.txt', 'b.txt'])
  })

  it('renders hostile file and folder names strictly as text', async () => {
    const hostileFile = '<img src=x onerror=alert(1)>'
    const hostileFolder = '../../<script>alert(1)</script>'
    vi.mocked(listBackupFiles).mockResolvedValue({
      path: '',
      items: [
        { name: hostileFolder, path: hostileFolder, isFolder: true, sizeBytes: 0, modifiedUtc: '2026-12-26T10:00:00Z' },
        { name: hostileFile, path: hostileFile, isFolder: false, sizeBytes: 42, modifiedUtc: '2026-12-26T10:00:00Z' },
      ],
      page: 1,
      pageSize: 100,
      totalCount: 2,
      skippedEntries: 0,
    })

    const { container } = mount()
    expect(await screen.findByText(hostileFile)).toBeInTheDocument()
    expect(screen.getByText(hostileFolder)).toBeInTheDocument()
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('script')).toBeNull()
  })

  it('shows customer-owned storage message with whole-backup button when no central replica exists', () => {
    const onDownloadWholeBackup = vi.fn()
    mount({ artifact: makeArtifact('s3'), onDownloadWholeBackup })
    expect(listBackupFiles).not.toHaveBeenCalled()
    expect(screen.getByText('Tek tek dosyalar yalnızca merkezi depolamadaki yedeklerde görüntülenebilir.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Tüm yedeği indir' }))
    expect(onDownloadWholeBackup).toHaveBeenCalledOnce()
  })

  it('lets a phone user browse a folder and download a single file from its row', async () => {
    setViewport(false)
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    vi.mocked(prepareSelectionDownload).mockResolvedValue({
      sessionId: 'session-1',
      downloadUrl: '/api/tenants/tenant-a/backup-artifacts/artifact-1/downloads/session-1/content',
      filename: 'rapor.txt',
      checksum: 'sha',
      sizeBytes: 1024,
      decrypted: true,
      direct: false,
      fileCount: 1,
    })

    mount()
    const downloadButton = await screen.findByRole('button', { name: 'rapor.txt dosyasını indir' })
    fireEvent.click(downloadButton)
    await waitFor(() => expect(click).toHaveBeenCalledOnce())
    expect(prepareSelectionDownload).toHaveBeenCalledWith('tenant-a', 'artifact-1', ['rapor.txt'])
  })

  it('works in controlled select mode for the restore wizard', async () => {
    const onSelectedPathsChange = vi.fn()
    mount({ mode: 'select', selectedPaths: ['docs'], onSelectedPathsChange })
    expect(await screen.findByRole('checkbox', { name: 'docs klasörünü seç' })).toBeChecked()
    expect(screen.queryByRole('button', { name: 'İndir' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('checkbox', { name: 'rapor.txt dosyasını seç' }))
    expect(onSelectedPathsChange).toHaveBeenCalledWith(['docs', 'rapor.txt'])
  })

  it('keeps the selection when opening a folder and going back in select mode', async () => {
    const onSelectedPathsChange = vi.fn()
    vi.mocked(listBackupFiles)
      .mockResolvedValueOnce(rootListing)
      .mockResolvedValueOnce({
        path: 'docs',
        items: [{ name: 'Raporlar', path: 'docs/Raporlar', isFolder: true, sizeBytes: 2048, modifiedUtc: '2026-12-26T10:00:00Z' }],
        page: 1,
        pageSize: 100,
        totalCount: 1,
        skippedEntries: 0,
      })
      .mockResolvedValueOnce(rootListing)

    mount({ mode: 'select', selectedPaths: ['rapor.txt'], onSelectedPathsChange })
    expect(await screen.findByRole('checkbox', { name: 'rapor.txt dosyasını seç' })).toBeChecked()

    fireEvent.click(screen.getByRole('button', { name: 'docs' }))
    expect(await screen.findByRole('button', { name: 'Raporlar' })).toBeInTheDocument()
    expect(screen.queryByRole('checkbox', { name: 'rapor.txt dosyasını seç' })).not.toBeInTheDocument()

    fireEvent.click(within(screen.getByRole('navigation', { name: 'Klasör yolu' })).getByRole('button', { name: 'Yedek' }))
    expect(await screen.findByRole('checkbox', { name: 'rapor.txt dosyasını seç' })).toBeChecked()
    expect(within(screen.getByRole('region', { name: 'Seçilen öğeler' })).getByText(/1 öğe seçildi/)).toBeInTheDocument()
  })

  it('shows children selected by their folder without adding each child to the selection', async () => {
    const nested = { name: 'içerik.txt', path: 'docs/içerik.txt', isFolder: false, sizeBytes: 1024, modifiedUtc: rootListing.items[0]!.modifiedUtc }
    vi.mocked(listBackupFiles)
      .mockResolvedValueOnce(rootListing)
      .mockResolvedValueOnce({ ...rootListing, path: 'docs', items: [nested], totalCount: 1 })
    mount()
    fireEvent.click(await screen.findByRole('checkbox', { name: 'docs klasörünü seç' }))
    fireEvent.click(screen.getByRole('button', { name: 'docs' }))
    const child = await screen.findByRole('checkbox', { name: 'içerik.txt dosyasını seç' })
    expect(child).toHaveAttribute('aria-disabled', 'true')
    expect(child).toBeChecked()
    const selectPage = screen.getByRole('checkbox', { name: 'Bu sayfadaki tüm öğeleri seç' })
    expect(selectPage).toHaveAttribute('aria-disabled', 'true')
    expect(selectPage).toBeChecked()
    expect(within(screen.getByRole('region', { name: 'Seçilen öğeler' })).getByText(/1 öğe seçildi/)).toBeInTheDocument()
  })

it('shows the folder of each search hit in the row and accessible labels', async () => {
  vi.mocked(listBackupFiles).mockResolvedValue({
    path: '',
    items: [
      { name: 'Raporlar', path: 'docs/Raporlar', isFolder: true, sizeBytes: 0, modifiedUtc: '2026-12-26T10:05:00Z' },
      { name: 'rapor.txt', path: 'docs/Raporlar/rapor.txt', isFolder: false, sizeBytes: 1024, modifiedUtc: '2026-12-26T10:05:00Z' },
    ],
    page: 1,
    pageSize: 100,
    totalCount: 2,
    skippedEntries: 0,
  })
  mount({ mode: 'download' })
  const search = screen.getByRole('searchbox', { name: 'Bu klasörde ara' })
  fireEvent.change(search, { target: { value: 'rapor' } })
  fireEvent.keyDown(search, { key: 'Enter' })
  expect(await screen.findByRole('checkbox', { name: 'rapor.txt (docs/Raporlar) dosyasını seç' })).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Raporlar (docs) klasörünü aç' })).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'rapor.txt (docs/Raporlar) dosyasını indir' })).toBeInTheDocument()
})

it('shows skipped entries warning in browser and on prepared download, and handles transient errors with retry', async () => {
  const onBrowseUnavailable = vi.fn()
  const { ApiError } = await import('@/lib/api/client')
  vi.mocked(listBackupFiles)
    .mockRejectedValueOnce(new ApiError(409, { error: 'try_again_later' }))
    .mockResolvedValueOnce({ ...rootListing, skippedEntries: 3 })
  vi.mocked(prepareSelectionDownload).mockResolvedValue({
    sessionId: 'session-1',
    downloadUrl: '/api/tenants/tenant-a/backup-artifacts/artifact-1/downloads/session-1/content',
    filename: 'rapor.txt',
    checksum: 'sha',
    sizeBytes: 1024,
    decrypted: true,
    direct: false,
    fileCount: 1,
    skippedEntries: 3,
  })
  vi.mocked(getDownloadStatus).mockResolvedValue({ sessionId: 'session-1', state: 'Completed', failureCode: null, transferredBytes: 1024 })
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})

  mount({ mode: 'download', onBrowseUnavailable })
  expect(await screen.findByRole('alert')).toHaveTextContent(/hazırlanıyor|yoğun/i)
  expect(onBrowseUnavailable).not.toHaveBeenCalledWith(true)

  fireEvent.click(screen.getByRole('button', { name: /Tekrar dene/i }))
  expect(await screen.findByText(/3 öğe bu listede gösterilmiyor/)).toBeVisible()
  expect(onBrowseUnavailable).toHaveBeenCalledWith(false)

  fireEvent.click(screen.getByRole('button', { name: 'rapor.txt dosyasını indir' }))
  expect(await screen.findByText(/3 öğe bu indirmeye dahil edilmedi/)).toBeVisible()
  expect(await screen.findByText(/1,02 KB aktarıldı/)).toBeVisible()
})

it('focuses the list and announces the new folder after navigation', async () => {
  vi.mocked(listBackupFiles)
    .mockResolvedValueOnce(rootListing)
    .mockResolvedValueOnce({ path: 'docs', items: [], page: 1, pageSize: 100, totalCount: 0, skippedEntries: 0 })
  mount()
  fireEvent.click(await screen.findByRole('button', { name: 'docs' }))
  expect(await screen.findByText('Bu klasörde dosya yok.')).toBeInTheDocument()
  await waitFor(() => expect(document.activeElement).toHaveAttribute('tabindex', '-1'))
  expect(screen.getByText('docs klasörü açıldı')).toBeInTheDocument()
})

it('shows the concurrent download limit reported by the status poll', async () => {
  vi.mocked(listBackupFiles).mockResolvedValue(rootListing)
  vi.mocked(prepareSelectionDownload).mockResolvedValue({
    sessionId: 'session-429',
    downloadUrl: '/api/tenants/tenant-a/backup-artifacts/artifact-1/downloads/session-429/content',
    filename: 'rapor.txt',
    checksum: 'sha',
    sizeBytes: 1024,
    decrypted: true,
    direct: false,
    fileCount: 1,
    skippedEntries: 0,
  })
  vi.mocked(getDownloadStatus).mockResolvedValue({ sessionId: 'session-429', state: 'Ready', failureCode: null, transferredBytes: 0 })
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {
    vi.mocked(getDownloadStatus).mockResolvedValue({ sessionId: 'session-429', state: 'Failed', failureCode: 'too_many_downloads', transferredBytes: 0 })
  })
  mount({ mode: 'download' })
  fireEvent.click(await screen.findByRole('button', { name: 'rapor.txt dosyasını indir' }))
  expect(await screen.findByRole('alert', {}, { timeout: 3_000 })).toHaveTextContent(/en fazla iki seçili indirme/i)
  expect(screen.queryByText(/İndirme başlatıldı/)).not.toBeInTheDocument()
})
})
