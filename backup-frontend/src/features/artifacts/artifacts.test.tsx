import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import axe from 'axe-core'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, MemoryRouter, Route, RouterProvider, Routes, useParams } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ArtifactDetail } from '@/pages/artifacts/artifact-detail-page'
import { ApiError, apiRequest } from '@/lib/api/client'
import type { BackupArtifact, BackupReplica } from './types'
import { canCancelDeletion, deletionHasScheduledWork, deletionInProgress } from './format'
import { getDownloadAvailability } from './api'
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
  getDownloadAvailability: vi.fn().mockResolvedValue({ available: false, reason: 'replica_unavailable', replicas: [], checksum: 'abc123', sizeBytes: 4096 }),
  listReplicaRepairs: vi.fn().mockResolvedValue([]),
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
  return <ArtifactDetail key={id} id={id} />
}
function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  render(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/artifacts/artifact-a']}><Routes>
    <Route path="/tenants/:tenantId/artifacts/:id" element={<Page />} />
  </Routes></MemoryRouter></QueryClientProvider>)
  return client
}
const request = vi.mocked(apiRequest)
const noRestoreTargets = { agents: [], targets: [] }
const answering = (path: string, current: unknown) => path.endsWith('/delete-check') ? { warning: null, reason: null } : path.endsWith('/restore-targets') ? noRestoreTargets : path.includes('/restores?') ? { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 } : current
afterEach(() => { cleanup(); vi.clearAllMocks() })
beforeEach(() => { permissions.role = 'UserAdmin' })
const trigger = () => screen.getByRole("button", { name: "Teknik ayrıntılar" })
const openDetails = () => fireEvent.click(trigger())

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
    await screen.findByText('Kısaca durum')
    expect(screen.queryByRole('button', { name: 'İndir' })).not.toBeInTheDocument()
    expect(screen.getByText('Platform yöneticileri doğrudan indirme yapamaz. İndirmek için bu yedek dosyasına ait etkin bir paylaşım gerekir.')).toBeVisible()
    expect(getDownloadAvailability).not.toHaveBeenCalled()
  })
  it('does not ask for restore tests without an artifact id', async () => {
    request.mockImplementation(async (path) => answering(path, artifact()))
    const view = render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ArtifactDetail id="" /></QueryClientProvider>)
    await act(async () => { await Promise.resolve() })
    expect(request.mock.calls.some(call => String(call[0]).includes('/restores?'))).toBe(false)
    expect((await axe.run(view.container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
  })
  it('shows PostgreSQL archive facts without SQL Server physical backup metadata', async () => {
    request.mockImplementation(async (path) => answering(path, artifact({ backupMetadata: {
      engine: 'postgres', databaseName: 'sales', backupType: 'Full', backupStartedAt: null, backupFinishedAt: null,
      instance: { serverName: 'pg-host', version: '18.6', instanceName: null, edition: null, hostPlatform: null }, sqlDetails: null,
      verification: { state: 'Passed', method: 'pg_restore-full-read', startedAt: null, finishedAt: null },
      appliedOptions: { copyOnly: false, checksum: true, compression: true },
      postgreSqlDetails: { archiveFormat: 'custom', clientVersion: '18.6', encoding: 'UTF8', collation: 'C', dataChecksums: 'on', databaseSizeBytes: '16384', extensions: 'hstore' },
    } })))
    mount()
    await screen.findByText('Kısaca durum')
    expect(screen.queryByText('UTF8')).not.toBeInTheDocument()
    openDetails()
    expect(screen.getByRole('heading', { name: /PostgreSQL/ })).toBeVisible()
    expect(screen.getByText('UTF8')).toBeVisible()
    expect(screen.getByText('hstore')).toBeInTheDocument()
    expect(screen.queryByText("Kurtarma modeli")).not.toBeInTheDocument()
    expect(screen.queryByText("SQL Server sürüm türü")).not.toBeInTheDocument()
  })
  it('clears the opened details and destructive confirmation when navigating to another Artifact', async () => {
    request.mockImplementation(async (path) => answering(path, artifact()))
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const router = createMemoryRouter([{ path: '/tenants/:tenantId/artifacts/:id', element: <Page /> }], { initialEntries: ['/tenants/tenant-a/artifacts/artifact-a'] })
    render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>)
    await screen.findByText('Kısaca durum')
    openDetails()
    fireEvent.click(screen.getByRole('button', { name: 'Sil' }))
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
    await act(async () => { await router.navigate('/tenants/tenant-a/artifacts/artifact-b') })
    await screen.findByText('Kısaca durum')
    expect(trigger()).toHaveAttribute('aria-expanded', 'false')
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(request.mock.calls.some(([, options]) => options?.method === 'DELETE')).toBe(false)
  })

  it('warns before the last backup is deleted and sends that the warning was seen', async () => {
    request.mockImplementation(async (path, options) => path.endsWith('/delete-check') ? { warning: 'last_backup', reason: null }
      : options?.method === 'DELETE' ? pending() : answering(path, artifact()))
    const { dialog, confirm } = await openDeletion()
    expect(await within(dialog).findByText('Bu, geri yüklenebilir son yedek')).toBeInTheDocument()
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
    expect(screen.getAllByText('Silme bekliyor').length).toBeGreaterThan(0)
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
    expect(screen.getByText('Kısaca durum')).toBeVisible()
  })

  it('Agent bekleyişini açıkça gösterir ve henüz başlanmamış silmeyi iptal edilebilir tutar', async () => {
    request.mockResolvedValue(pending({ waitingForAgent: true, deleteFailureCode: 'agent_unavailable', deleteNextAttemptAt: '2099-10-06T10:05:00Z' }))
    mount()
    await screen.findByRole('button', { name: 'Silmeyi iptal et' })
    expect(await screen.findByText(/Fiziksel silme için yedekleme bilgisayarı bekleniyor/)).toBeVisible()
    expect(screen.getByRole('button', { name: 'Silmeyi iptal et' })).toBeInTheDocument()
    expect(screen.getByText('Sonraki silme denemesi')).toBeInTheDocument()
    expect(screen.getByText('Silme yürütücüsü')).toBeInTheDocument()
  })

  it('silme başlamış veya başarısız olmuşsa iptal sunmaz; hata içeriğini basmaz', async () => {
    request.mockResolvedValue(pending({ status: 'DeleteFailed', deleteAttempts: 1, deleteFailureCode: 'secret path /db/password=hidden' }))
    mount()
    await screen.findByText(/Silme isteği bu aşamada artık iptal edilemez/)
    expect(screen.queryByRole('button', { name: 'Silmeyi iptal et' })).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent('Silme tamamlanamadı')
    expect(screen.queryByText(/password=hidden/)).not.toBeInTheDocument()
  })

  it('retention cleanup failure of a failed replica does not headline the artifact as deletion failed', async () => {
    const current = artifact({
      replicas: [
        { ...replica, id: 'replica-central' },
        { ...replica, id: 'replica-sftp', storageProvider: 'sftp', status: 'DeleteFailed', usable: false, verificationState: 'Failed', deleteReason: 'RetentionExpired', deleteFailureCode: 'host_key_mismatch', deleteAttempts: 2, deleteNextAttemptAt: null },
      ],
    })
    request.mockImplementation(async (path) => answering(path, current))
    mount()
    const summary = within(await screen.findByText('Kısaca durum').then(el => el.closest('section')!))
    expect(summary.getByText('Sağlam')).toBeInTheDocument()
    expect(summary.queryByText('Silme başarısız')).not.toBeInTheDocument()
    expect(screen.queryByText(/Fiziksel silme tamamlanamadı/)).not.toBeInTheDocument()
    expect(await screen.findByText(failureMessage('host_key_mismatch'), { exact: false })).toBeInTheDocument()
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

  it('silinmiş kaydı fiziksel dosyasız geçmiş olarak tutar ve storage key veya iç kimlikleri göstermez', async () => {
    request.mockResolvedValue(artifact({ state: 'Deleted', replicas: [{ ...replica, status: 'Deleted', usable: false, deletedAt: '2026-10-06T10:00:00Z' }] }))
    mount()
    await screen.findByText(/Bu yedek geri yüklenemez/)
    openDetails()
    expect(await screen.findByText(/Fiziksel dosya kaldırıldı/)).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Sil' })).not.toBeInTheDocument()
    expect(screen.queryByText('replica-internal')).not.toBeInTheDocument()
    expect(screen.queryByText('not-shown-key')).not.toBeInTheDocument()
    expect(screen.queryByText('attempt-internal')).not.toBeInTheDocument()
  })

  it('önce dosyanın sağlam olup olmadığını, geri yüklenip yüklenemeyeceğini ve ne zaman silineceğini söyler', async () => {
    request.mockImplementation(async (path) => answering(path, artifact()))
    mount()
    await screen.findByText('Kısaca durum')
    for (const label of ['Yedek sonucu', 'Bütünlük', 'Doğrulanmış kopyalar', 'Geri yükleme testi', 'Saklama ve silme']) expect(screen.getAllByText(label)[0]).toBeVisible()
    expect(screen.getByText('Sağlam')).toBeVisible()
    expect(screen.getByText('1 doğrulanmış kopya')).toBeVisible()
    expect(await screen.findByText('Test edilmedi')).toBeVisible()
    expect(screen.queryAllByText('abc123')).toHaveLength(0)
    expect(trigger()).toHaveAttribute('aria-expanded', 'false')
    openDetails()
    expect(screen.getAllByText('abc123')[0]).toBeVisible()
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).getByRole('button', { name: 'Kopyala' })).toBeVisible()
  })

  it('doğrulanmış kopya yoksa sağlam demez; silinmiş dosya geri yüklenemez', async () => {
    request.mockResolvedValue(artifact({ state: 'Unverified', replicas: [{ ...replica, verificationState: 'Failed', usable: false }] }))
    mount()
    await screen.findByText('Kısaca durum')
    expect(screen.getAllByText('Doğrulanmadı').length).toBeGreaterThan(0)
    expect(screen.queryByText('Siliniyor')).not.toBeInTheDocument()
    expect(screen.queryByText('Sağlam')).not.toBeInTheDocument()
    cleanup()
    request.mockResolvedValue(artifact({ state: 'Deleted', replicas: [{ ...replica, status: 'Deleted', usable: false, deletedAt: '2026-10-06T10:00:00Z' }] }))
    mount()
    await screen.findByText(/Bu yedek geri yüklenemez/)
    expect(screen.queryByText('Kısaca durum')).not.toBeInTheDocument()
  })

  it('saklama süresini ve etkin silme korumasını silme cevabında gösterir', async () => {
    request.mockImplementation(async (path) => answering(path, artifact({ retentionExpiresAt: '2099-01-01T00:00:00Z', retentionPinnedAt: null })))
    mount()
    await screen.findByText('Kısaca durum')
    expect(screen.getByText(/Saklama süresi dolunca silinir/)).toBeVisible()
    cleanup()
    request.mockImplementation(async (path) => answering(path, artifact({ retentionExpiresAt: '2026-11-05T10:02:00Z', retentionPinnedAt: '2026-10-07T00:00:00Z' })))
    mount()
    await screen.findByText('Kısaca durum')
    expect(screen.getByText(/Otomatik silme koruması etkin/)).toBeVisible()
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

describe('Backup file page design language', () => {
  const noContrast = { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }
  const verifier = {
    artifactId: 'artifact-a', sourceDatabase: 'Accounting', backupType: 'Full', sizeBytes: 4096,
    agents: [{ agentId: 'agent-1', hostName: 'Verifier', status: 'Active', connectivity: 'online', canRestore: true, canPrecheck: true, canDiscover: true, canVerify: true, sourceEligible: true, sourceAccess: 'CentralStorage', rejectionCode: null, rejectionMessage: null }],
    targets: [{ jobId: 'job-internal', jobName: 'Günlük SQL', agentId: 'agent-1', database: 'Accounting', target: { host: 'sql1', port: 1433, integratedSecurity: false, databaseCredentialReference: 'ref', encrypt: true, trustServerCertificate: false } }],
  }
  const serve = (current: BackupArtifact) => request.mockImplementation(async (path) => {
    if (path.endsWith('/restore-targets')) return verifier
    if (path.includes('restores')) return { items: [], totalCount: 0, page: 1, pageSize: 10 }
    return current
  })

  it('lists the copies in the shared table with status badges', async () => {
    serve(artifact())
    mount()
    await screen.findByText('Kısaca durum')
    openDetails()
    const table = screen.getByRole('table', { name: 'Kopyalar' })
    expect(within(table).getByText('Doğrulandı').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(within(table).getByText(/Evet · dosya korunuyor/)).toBeVisible()
    expect(within(table).getByText('Backup storage')).toBeVisible()
  })

  it('offers every change on a desktop and keeps the answers', async () => {
    serve(artifact())
    mount()
    expect(await screen.findByRole('button', { name: 'Sil' })).toBeVisible()
    expect(screen.getByRole('button', { name: 'Paylaş' })).toBeVisible()
    expect(await screen.findByRole('button', { name: 'Geri yükleme testi başlat' })).toBeVisible()
  })

  it('is view-only on a phone: no delete, share or verification start, facts stay', async () => {
    setViewport(false)
    serve(artifact())
    mount()
    await screen.findByText('Kısaca durum')
    expect(await screen.findByText('Henüz test edilmedi.')).toBeVisible()
    for (const name of ['Sil', 'Paylaş', 'Geri yükleme testi başlat']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
    expect(screen.getByText('Sağlam')).toBeVisible()
    openDetails()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(screen.getByText('Backup storage')).toBeVisible()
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

  it('has no detectable accessibility violations on desktop and on a phone', async () => {
    serve(artifact())
    mount()
    await screen.findByText('Kısaca durum')
    openDetails()
    expect((await axe.run(document.body, noContrast)).violations).toEqual([])
    cleanup()
    setViewport(false)
    mount()
    await screen.findByText('Kısaca durum')
    openDetails()
    expect((await axe.run(document.body, noContrast)).violations).toEqual([])
  })
})
