import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import axe from 'axe-core'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ArtifactActions } from './artifact-actions'
import { ArtifactTechnical } from './artifact-technical'
import { ApiError, apiRequest } from '@/lib/api/client'
import type { BackupArtifact, BackupReplica } from './types'
import { canCancelDeletion, deletionHasScheduledWork, deletionInProgress } from './format'
import { getDownloadAvailability, getDownloadStatus, prepareDownload } from './api'
import { failureMessage } from '@/lib/api/failure-messages'
import type * as ArtifactApi from './api'

vi.mock('@/lib/api/client', () => ({
  apiRequest: vi.fn(),
  API_BASE_URL: '/api',
  tenantPath: (tenantId: string, path: string) => `tenants/${tenantId}/${path}`,
  ApiError: class ApiError extends Error {
    status: number
    code?: string
    reason?: string
    fields = {}
    constructor(status: number, body: { error?: string; reason?: string } = {}) { super(); this.status = status; this.code = body.error; this.reason = body.reason }
  },
}))
const permissions = vi.hoisted(() => ({ role: 'UserAdmin' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: permissions.role } }) }))

vi.mock('./api', async (importOriginal) => ({
  ...await importOriginal<typeof ArtifactApi>(),
  prepareDownload: vi.fn(),
  getDownloadStatus: vi.fn(),
  getDownloadAvailability: vi.fn().mockResolvedValue({ available: false, reason: 'replica_unavailable', replicas: [], checksum: 'abc123', sizeBytes: 4096 }),
}))
const replica: BackupReplica = {
  id: 'replica-internal', storageProvider: 'Local', storageConnectionId: 'connection-local', storageTarget: 'Backup storage', key: 'not-shown-key',
  sizeBytes: 4096, checksum: 'abc123', checksumAlgorithm: 'SHA256', verificationState: 'Verified', verificationMethod: 'ReadBack',
  createdAt: '2026-10-05T10:00:00Z', verifiedAt: '2026-10-05T10:01:00Z', status: 'Available', usable: true,
  deleteRequestedAt: null, deleteAfter: null, deleteReason: null, deletedAt: null, deleteAttempts: 0,
  deleteFailureCode: null, deleteNextAttemptAt: null, deletionExecutor: 'Agent', waitingForAgent: false,
}
function artifact(overrides: Partial<BackupArtifact> = {}): BackupArtifact {
  return {
    id: 'artifact-a', sizeBytes: 4096, sourceChecksum: 'source123', artifactChecksum: 'abc123', checksumAlgorithm: 'SHA256',
    createdAt: '2026-10-05T10:00:00Z', acceptedAt: '2026-10-05T10:02:00Z', retentionExpiresAt: '2026-11-05T10:02:00Z', retentionPinnedAt: null,
    state: 'Available', deleteAfter: null, deleteReason: null, runId: 'run-internal', jobId: 'job-internal', attemptId: 'attempt-internal',
    jobName: 'Günlük SQL', databaseName: 'Accounting', agentName: 'SQL Agent', backupType: 'Full', cancelDeleteAllowed: true, replicas: [{ ...replica }], ...overrides,
  }
}
function pending(overrides: Partial<BackupReplica> = {}) {
  return artifact({ state: 'DeletePending', deleteAfter: '2099-10-06T10:00:00Z', replicas: [{ ...replica, status: 'DeletePending', deleteAfter: '2099-10-06T10:00:00Z', ...overrides }] })
}
function Page() {
  const { id = '' } = useParams()
  return <ArtifactActions key={id} id={id} />
}
function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  render(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/artifacts/artifact-a']}><Routes>
    <Route path="/tenants/:tenantId/artifacts/:id" element={<Page />} />
  </Routes></MemoryRouter></QueryClientProvider>)
  return client
}
const request = vi.mocked(apiRequest)
const answering = (path: string, current: unknown) => path.endsWith('/delete-check') ? { warning: null, reason: null } : current
afterEach(() => { cleanup(); vi.clearAllMocks() })
beforeEach(() => { permissions.role = 'UserAdmin' })
async function openDeletion() {
  mount()
  fireEvent.click(await screen.findByRole('button', { name: 'Sil' }))
  const dialog = await screen.findByRole('alertdialog')
  fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'Accounting' } })
  return { dialog, confirm: within(dialog).getByRole('button', { name: 'Bekleme süresini başlat' }) }
}

describe('Backup dosyaları', () => {
  it('does not offer artifact content to a platform administrator', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path) => answering(path, artifact()))
    mount()
    await screen.findByRole('button', { name: 'Sil' })
    expect(screen.queryByRole('button', { name: 'İndir' })).not.toBeInTheDocument()
    expect(screen.getByText('Platform yöneticileri doğrudan indirme yapamaz. İndirmek için bu yedek dosyasına ait etkin bir paylaşım gerekir.')).toBeVisible()
    expect(getDownloadAvailability).not.toHaveBeenCalled()
  })
  it('warns before the last backup is deleted and sends that the warning was seen', async () => {
    request.mockImplementation(async (path, options) => path.endsWith('/delete-check') ? { warning: 'last_backup', reason: null }
      : options?.method === 'DELETE' ? pending() : answering(path, artifact()))
    const { dialog, confirm } = await openDeletion()
    expect(await within(dialog).findByText('Bu, geri yüklenebilir son yedek')).toBeInTheDocument()
    expect(within(dialog).getByText('Silerseniz bu işte eksiksiz geri yüklenebilecek bir yedek kalmaz.')).toBeInTheDocument()
    await waitFor(() => expect(confirm).toBeEnabled())
    expect((await axe.run(dialog, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
    fireEvent.click(confirm)
    await screen.findByText(/Silme isteği alındı/)
    expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-a?seenWarning=last_backup', { method: 'DELETE' })
  })

  it('shows the warning when the server refuses because the backup became the last one', async () => {
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'DELETE') throw new ApiError(409, { error: 'last_backup' })
      return answering(path, artifact())
    })
    const { dialog, confirm } = await openDeletion()
    await waitFor(() => expect(confirm).toBeEnabled())
    fireEvent.click(confirm)
    expect(await within(dialog).findByText(/^Silinmedi:/)).toBeInTheDocument()
    expect(within(dialog).getByText('Bu, geri yüklenebilir son yedek')).toBeInTheDocument()
    await waitFor(() => expect(within(dialog).getByRole('alert').parentElement).toHaveFocus())
    expect(dialog).not.toHaveTextContent('409')
  })

  it('says last backup without restorable for a backup that can only be downloaded', async () => {
    request.mockImplementation(async (path) => path.endsWith('/delete-check') ? { warning: 'last_backup', reason: 'download_only' } : answering(path, artifact()))
    const { dialog } = await openDeletion()
    expect(await within(dialog).findByText('Bu, son yedek')).toBeInTheDocument()
  })

  it('asks the server again each time the dialog opens, also with the cache time of the app', async () => {
    let checks = 0
    request.mockImplementation(async (path) => {
      if (path.endsWith('/delete-check')) checks += 1
      return answering(path, artifact())
    })
    const client = mount()
    client.setDefaultOptions({ queries: { retry: false, staleTime: 30_000 } })
    for (const expected of [1, 2]) {
      fireEvent.click(await screen.findByRole('button', { name: 'Sil' }))
      await waitFor(() => expect(checks).toBe(expected))
      fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Vazgeç' }))
      await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
    }
  })

  it('offers to try again when the check fails', async () => {
    let failing = true
    request.mockImplementation(async (path) => {
      if (path.endsWith('/delete-check') && failing) throw new ApiError(500)
      return answering(path, artifact())
    })
    const { dialog, confirm } = await openDeletion()
    const retry = await within(dialog).findByRole('button', { name: 'Yeniden dene' })
    expect(confirm).toBeDisabled()
    failing = false
    fireEvent.click(retry)
    await waitFor(() => expect(confirm).toBeEnabled())
  })

  it('says why a deletion is refused when other restore points need the backup', async () => {
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'DELETE') throw new ApiError(409, { error: 'needed_by_restore_path', reason: 'restore_path' })
      return answering(path, artifact())
    })
    const { dialog, confirm } = await openDeletion()
    await waitFor(() => expect(confirm).toBeEnabled())
    fireEvent.click(confirm)
    expect(await within(dialog).findByText(/Başka geri yükleme noktaları bu yedeğe ihtiyaç duyuyor/)).toBeInTheDocument()
  })

  it('silme isteği için dosyanın adını yazdırır ve fiziksel silme yerine bekleme süresini başlatır', async () => {
    let current = artifact()
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'DELETE') current = pending()
      return answering(path, current)
    })
    const client = mount()
    const invalidate = vi.spyOn(client, 'invalidateQueries')
    fireEvent.click(await screen.findByRole('button', { name: 'Sil' }))
    const dialog = await screen.findByRole('alertdialog')
    for (const heading of ["Ne olacak?", "Kimleri etkiler?", "Geri alınabilir mi?"]) expect(within(dialog).getByText(heading)).toBeInTheDocument()
    const confirm = within(dialog).getByRole('button', { name: 'Bekleme süresini başlat' })
    expect(confirm).toBeDisabled()
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'accounting' } })
    expect(confirm).toBeDisabled()
    fireEvent.click(confirm)
    expect(request.mock.calls.some(([, options]) => options?.method === 'DELETE')).toBe(false)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'Accounting' } })
    await waitFor(() => expect(confirm).toBeEnabled())
    fireEvent.click(confirm)
    await screen.findByText(/Silme isteği alındı/)
    expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-a', { method: 'DELETE' })
    expect(screen.getByText(/Fiziksel silmeye kalan süre/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Silmeyi iptal et' })).toBeEnabled()
    expect(screen.queryByRole('link', { name: 'Veritabanını geri yükle' })).not.toBeInTheDocument()
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'backup-artifacts'] })
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'dashboard'] })
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'backup-runs'] })
  })

  it('fiziksel silme başlamadan önce iptal eder', async () => {
    let current = pending()
    request.mockImplementation(async (_path, options) => {
      if (options?.method === 'POST') current = artifact()
      return current
    })
    mount()
    fireEvent.click(await screen.findByRole('button', { name: 'Silmeyi iptal et' }))
    await screen.findByText("Silme iptal edildi. Yedekleme dosyaları korunuyor.")
    expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-a/cancel-delete', { method: 'POST' })
    expect(screen.queryByRole('button', { name: 'Silmeyi iptal et' })).not.toBeInTheDocument()
  })

  it('Agent bekleyişini açıkça gösterir ve henüz başlanmamış silmeyi iptal edilebilir tutar', async () => {
    request.mockResolvedValue(pending({ waitingForAgent: true, deleteFailureCode: 'agent_unavailable', deleteNextAttemptAt: '2099-10-06T10:05:00Z' }))
    mount()
    await screen.findByRole('button', { name: 'Silmeyi iptal et' })
    expect(screen.getByText(failureMessage('agent_unavailable', 'delete'), { exact: false })).toBeVisible()
    expect(screen.getByRole('button', { name: 'Silmeyi iptal et' })).toBeInTheDocument()
  })

  it('silme başlamış veya başarısız olmuşsa iptal sunmaz; hata içeriğini basmaz', async () => {
    request.mockResolvedValue(pending({ status: 'DeleteFailed', deleteAttempts: 1, deleteFailureCode: 'secret path /db/password=hidden' }))
    mount()
    await screen.findByText(/Silme isteği bu aşamada artık iptal edilemez/)
    expect(screen.queryByRole('button', { name: 'Silmeyi iptal et' })).not.toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Kopya silme sorunları' })).toHaveTextContent(failureMessage('unmapped secret', 'delete'))
    expect(screen.queryByText(/password=hidden/)).not.toBeInTheDocument()
  })

  it('stops a retrying replica only after confirmation and shows that storage remains accounted', async () => {
    let current = pending({ status: 'DeleteFailed', deleteFailureCode: 'network_denied', deleteNextAttemptAt: '2099-10-06T10:05:00Z' })
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'POST' && path.endsWith('/abandon-delete')) {
        current = pending({ status: 'DeleteFailed', deleteFailureCode: 'network_denied', deleteNextAttemptAt: null, deleteAbandonedAt: '2099-10-06T10:00:00Z' })
      }
      return answering(path, current)
    })
    mount()
    fireEvent.click(await screen.findByRole('button', { name: 'Bu kopya için silmeyi durdur' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText(/kota kullanımı korunur/)).toBeVisible()
    expect(request.mock.calls.some(([path]) => path.endsWith('/abandon-delete'))).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: 'Denemeleri durdur' }))
    await screen.findByText(/Dosya depolamada kalabilir ve kota kullanmaya devam eder/)
    expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-a/replicas/replica-internal/abandon-delete', { method: 'POST' })
    expect(screen.queryByRole('button', { name: 'Bu kopya için silmeyi durdur' })).not.toBeInTheDocument()
  })

  it('shows a revoked owner as a terminal failure without claiming the copy was deleted', async () => {
    request.mockResolvedValue(pending({ status: 'DeleteFailed', deleteFailureCode: 'agent_revoked', deleteNextAttemptAt: null }))
    mount()
    expect(await screen.findAllByText(/yetkisi iptal edildiği için bu kopya silinemiyor/)).not.toHaveLength(0)
    expect(screen.getByText(/Dosya depolamada kalabilir ve kota kullanmaya devam eder/)).toBeVisible()
    expect(screen.getByRole('button', { name: 'Bu kopyanın sorununu kabul et' })).toBeInTheDocument()
    expect(screen.queryByText(/Fiziksel silme işleminin başlaması bekleniyor/)).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Silmeyi yeniden dene' })).not.toBeInTheDocument()
  })

  it('retries a stopped platform deletion once on request and shows the next attempt', async () => {
    let current = pending({ status: 'DeleteFailed', deleteFailureCode: 'network_denied', deleteNextAttemptAt: null, deletionExecutor: 'Backend', deleteAttempts: 6 })
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'POST' && path.endsWith('/retry-delete')) {
        current = pending({ status: 'DeleteFailed', deleteFailureCode: 'network_denied', deleteNextAttemptAt: '2099-10-06T10:05:00Z', deletionExecutor: 'Backend', deleteAttempts: 6 })
      }
      return answering(path, current)
    })
    mount()
    expect(await screen.findByText(/Dosya depolamada kalabilir ve kota kullanmaya devam eder/)).toBeVisible()
    fireEvent.click(screen.getByRole('button', { name: 'Silmeyi yeniden dene' }))
    await screen.findByText(/Kopya için yeni bir silme denemesi planlandı/)
    expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-a/replicas/replica-internal/retry-delete', { method: 'POST' })
    expect(screen.queryByRole('button', { name: 'Silmeyi yeniden dene' })).not.toBeInTheDocument()
    expect(screen.queryByText(/Dosya depolamada kalabilir ve kota kullanmaya devam eder/)).not.toBeInTheDocument()
  })

  it('bekleyen ve başarısız silmeyi takip eder, terminal geçmişte polling durur', () => {
    expect(deletionInProgress(pending())).toBe(true)
    expect(deletionInProgress(pending({ status: 'DeleteFailed', deleteAttempts: 1 }))).toBe(true)
    expect(deletionInProgress(artifact())).toBe(false)
    expect(deletionHasScheduledWork(pending({ status: 'DeleteFailed', deleteAttempts: 1 }))).toBe(false)
    expect(deletionHasScheduledWork(pending({ status: 'DeleteFailed', deleteNextAttemptAt: '2099-10-06T10:05:00Z' }))).toBe(true)
    expect(deletionInProgress(artifact({ state: 'Deleted' }))).toBe(false)
    expect(canCancelDeletion(pending())).toBe(true)
    expect(canCancelDeletion(pending({ status: 'Deleting', deleteAttempts: 1 }))).toBe(false)
    expect(canCancelDeletion(pending({ deleteAttempts: 1 }))).toBe(false)
    expect(canCancelDeletion({ ...pending(), cancelDeleteAllowed: false })).toBe(false)
  })
})

describe('Backup file actions on small and large screens', () => {
  const noContrast = { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }
  const serve = (current: BackupArtifact) => request.mockImplementation(async (path) => answering(path, current))

  it('offers delete and share on a desktop', async () => {
    serve(artifact())
    mount()
    expect(await screen.findByRole('button', { name: 'Sil' })).toBeVisible()
    expect(screen.getByRole('button', { name: 'Paylaş' })).toBeVisible()
  })

  it('is view-only on a phone: no delete or share', async () => {
    setViewport(false)
    serve(artifact())
    mount()
    await screen.findByRole('button', { name: 'İndir' })
    for (const name of ['Sil', 'Paylaş']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
  })
  it('keeps the deletion countdown but drops the cancel button on a phone', async () => {
    setViewport(false)
    serve(pending())
    mount()
    expect(await screen.findByText(/Fiziksel silmeye kalan süre/)).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Silmeyi iptal et' })).not.toBeInTheDocument()
  })

  it('shows failed deletions on a phone without retry or stop buttons', async () => {
    setViewport(false)
    serve(pending({ status: 'DeleteFailed', deleteFailureCode: 'network_denied', deleteNextAttemptAt: null, deletionExecutor: 'Backend', deleteAttempts: 6 }))
    mount()
    expect(await screen.findByText(/Dosya depolamada kalabilir ve kota kullanmaya devam eder/)).toBeVisible()
    for (const name of ['Silmeyi yeniden dene', 'Bu kopyanın sorununu kabul et', 'Silmeyi iptal et']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
  })


  it('keeps a deleted backup as history without a delete action or internal ids', async () => {
    serve(artifact({ state: 'Deleted', replicas: [{ ...replica, status: 'Deleted', usable: false, deletedAt: '2026-10-06T10:00:00Z' }] }))
    mount()
    await screen.findByText(/Bu yedek geri yüklenemez/)
    expect(screen.queryByRole('button', { name: 'Sil' })).not.toBeInTheDocument()
    for (const internal of ['replica-internal', 'not-shown-key', 'attempt-internal']) expect(screen.queryByText(internal)).not.toBeInTheDocument()
  })

  it.each([true, false])('has no detectable accessibility violations (large screen: %s)', async (large) => {
    setViewport(large)
    serve(artifact())
    mount()
    await screen.findByRole('button', { name: 'İndir' })
    expect((await axe.run(document.body, noContrast)).violations).toEqual([])
  })
})

describe('technical details of a backup file', () => {
  const show = (current: BackupArtifact) => {
    render(<MemoryRouter><ArtifactTechnical artifact={current} /></MemoryRouter>)
    fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
  }

  it('shows PostgreSQL archive facts without SQL Server physical backup metadata', () => {
    show(artifact({ backupMetadata: {
      engine: 'postgres', databaseName: 'sales', backupType: 'Full', backupStartedAt: null, backupFinishedAt: null,
      instance: { serverName: 'pg-host', version: '18.6', instanceName: null, edition: null, hostPlatform: null }, sqlDetails: null,
      verification: { state: 'Passed', method: 'pg_restore-full-read', startedAt: null, finishedAt: null },
      appliedOptions: { copyOnly: false, checksum: true, compression: true },
      postgreSqlDetails: { archiveFormat: 'custom', clientVersion: '18.6', encoding: 'UTF8', collation: 'C', dataChecksums: 'on', databaseSizeBytes: '16384', extensions: 'hstore' },
    } }))
    expect(screen.getByRole('heading', { name: /PostgreSQL/ })).toBeVisible()
    expect(screen.getByText('UTF8')).toBeVisible()
    expect(screen.getByText('hstore')).toBeInTheDocument()
    expect(screen.queryByText("Kurtarma modeli")).not.toBeInTheDocument()
    expect(screen.queryByText("SQL Server sürüm türü")).not.toBeInTheDocument()
  })

  it('lists the copies without storage keys or internal ids', () => {
    show(artifact({ state: 'Deleted', replicas: [{ ...replica, status: 'Deleted', usable: false, deletedAt: '2026-10-06T10:00:00Z' }] }))
    expect(screen.getByRole('table', { name: 'Kopyalar' })).toHaveTextContent('Backup storage')
    expect(screen.getByText(/Fiziksel dosya kaldırıldı/)).toBeVisible()
    for (const internal of ['replica-internal', 'not-shown-key', 'attempt-internal']) expect(screen.queryByText(internal)).not.toBeInTheDocument()
  })
})

describe('Download dialog', () => {
  it('still starts a download that becomes ready after the dialog was closed', async () => {
    request.mockImplementation(async (path) => answering(path, artifact()))
    vi.mocked(getDownloadAvailability).mockResolvedValue({ available: true, replicas: [], checksum: 'abc123', sizeBytes: 4096 } as never)
    vi.mocked(prepareDownload).mockResolvedValue({ sessionId: 's1', downloadUrl: '/api/downloads/s1', filename: 'a.bak' } as never)
    let state = 'Preparing'
    vi.mocked(getDownloadStatus).mockImplementation(async () => ({ state, transferredBytes: 0 }) as never)
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    mount()
    fireEvent.click(await screen.findByRole('button', { name: 'İndir' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Yedeklemeyi indir' }))
    await waitFor(() => expect(getDownloadStatus).toHaveBeenCalled())
    fireEvent.click(screen.getByRole('button', { name: 'Kapat' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    state = 'Ready'
    await waitFor(() => expect(click).toHaveBeenCalledTimes(1), { timeout: 3000 })
    click.mockRestore()
  })
})
