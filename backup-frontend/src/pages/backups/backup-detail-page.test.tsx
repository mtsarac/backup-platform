import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import axe from 'axe-core'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { createMemoryRouter, MemoryRouter, Route, RouterProvider, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { ApiError, apiRequest } from '@/lib/api/client'
import { errorMessage } from '@/lib/api/failure-messages'
import { makeRun } from '@/features/backups/test-data'
import { runStatuses } from '@/features/backups/presentation'
import type { BackupRun } from '@/features/backups/types'
import { BackupDetailPage } from './backup-detail-page'
import type { BackupArtifact } from '@/features/artifacts/types'
import type { RestorePointResolution } from '@/features/restores/types'
import { formatBytes, formatDateTime } from '@/lib/format'
import { changeLanguage } from '@/lib/i18n/runtime'
import { setViewport } from '@/test/viewport'

const state = vi.hoisted(() => ({
  query: { data: undefined as BackupRun | undefined, isPending: false, error: null as unknown },
  retry: { isPending: false, error: null as unknown, mutateAsync: vi.fn(), reset: vi.fn() },
  cancel: { isPending: false, error: null as unknown, mutateAsync: vi.fn(), reset: vi.fn() },
  pause: { isPending: false, error: null as unknown, mutateAsync: vi.fn(), reset: vi.fn() },
  resume: { isPending: false, error: null as unknown, mutateAsync: vi.fn(), reset: vi.fn() },
}))
vi.mock('@tanstack/react-query', async importOriginal => ({ ...await importOriginal<typeof import('@tanstack/react-query')>(), useQueryClient: () => ({ refetchQueries: vi.fn() }) }))
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof import('@/lib/api/client')>(), apiRequest: vi.fn(async (path: string) => path.endsWith('/storage-connections') ? { items: [] } : []) }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backups/hooks', () => ({ useBackup: () => state.query, useBackupActions: () => ({ retry: state.retry, cancel: state.cancel, pause: state.pause, resume: state.resume }) }))
vi.mock('@/features/artifacts/artifact-actions', () => ({ ArtifactActions: ({ id }: { id: string }) => <div data-testid="artifact-detail">{id}</div> }))
const restoreState = vi.hoisted(() => ({ chained: false, resolution: undefined as RestorePointResolution | undefined }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: restoreState.chained ? [{ id: 'job-id', plan: { entries: [{ backupType: 'Differential' }] } }] : [], isPending: false, error: null }) }))
vi.mock('@/features/restores/hooks', async (importOriginal) => ({ ...await importOriginal<typeof import('@/features/restores/hooks')>(), useRestorePoints: () => ({ data: restoreState.resolution, isPending: false, isFetching: false, isError: false, error: null, refetch: vi.fn() }) }))
function queryWrapper({ children }: { children: ReactNode }) {
  return <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
}


function renderDetail() {
  return render(<MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>, { wrapper: queryWrapper })
}

beforeEach(() => {
  setFeatureFlags({ sizeAnomaly: true })
  vi.clearAllMocks()
  state.query.data = makeRun()
  state.query.error = null
  restoreState.chained = false
  restoreState.resolution = undefined
  state.retry.error = null
  state.cancel.error = null
  state.retry.isPending = false
  state.retry.isPending = false
  state.cancel.isPending = false
  state.pause.isPending = false
  state.resume.isPending = false
  state.pause.error = null
  state.resume.error = null
})

describe('run detail controls and attention', () => {
  it.each(['Running', 'Failed', 'Paused'] as const)('keeps %s details view-only on a phone', (status) => {
    setViewport(false)
    state.query.data = makeRun({ status })
    renderDetail()
    for (const name of ['Yeniden dene', 'Duraklat', 'Devam et', 'İptal et']) {
      expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
    }
  })

  it.each([
    ['tr', 'Hazırlama alanında 50 bayt boş; en az 200 bayt gerekiyor. Yedekleme başlatılmadı.'],
    ['en', 'Staging has 50 bytes available; at least 200 bytes are needed. The backup was not started.'],
  ] as const)('shows staging shortage in %s', (language, message) => {
    changeLanguage(language)
    try {
      const run = makeRun({ status: 'Failed', reasonCode: 'StagingInvalid' })
      run.attempts[0] = { ...run.attempts[0]!, status: 'Failed', reasonCode: 'StagingInvalid', stagingNeededBytes: 200, stagingAvailableBytes: 50 }
      state.query.data = run
      renderDetail()
      expect(screen.getByText(message)).toBeInTheDocument()
    } finally { changeLanguage('tr') }
  })

  it('does not invent staging byte counts for an older agent', () => {
    state.query.data = makeRun({ status: 'Failed', reasonCode: 'StagingInvalid' })
    renderDetail()
    expect(screen.queryByText(/bayt boş/)).not.toBeInTheDocument()
  })

  it.each([
    ['Available', true],
    ['DeletePending', false],
    ['DeleteFailed', false],
    ['Deleted', false],
  ] as const)('a successful run whose backup file is %s offers the restore flow only when restorable', (artifactState, restorable) => {
    const run = makeRun({ status: 'Succeeded' })
    run.attempts[0]!.artifacts = [{ id: 'artifact-a', state: artifactState, backupType: 'Full', replicas: [{ verificationState: 'Verified', usable: true, status: 'Available' }] } as unknown as BackupArtifact]
    state.query.data = run
    renderDetail()
    fireEvent.click(screen.getByRole('tab', { name: 'Dosya işlemleri' }))
    expect(screen.getByTestId('artifact-detail')).toHaveTextContent('artifact-a')
    const link = screen.queryByRole('link', { name: 'Geri yükle' })
    if (restorable) expect(link).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-id/restore')
    else expect(link).not.toBeInTheDocument()
  })

  it.each(['Failed', 'Running'] as const)('a %s run shows no backup file panel and no restore action', (status) => {
    state.query.data = makeRun({ status })
    renderDetail()
    expect(screen.queryByTestId('artifact-detail')).not.toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
    if (status === 'Failed') expect(screen.getAllByRole('button', { name: 'Yeniden dene' }).length).toBeGreaterThan(0)
    else expect(screen.getByRole('button', { name: 'Duraklat' })).toBeInTheDocument()
  })
  it('does not ask for restore tests before the run has an artifact', async () => {
    renderDetail()
    await waitFor(() => expect(screen.getByText('Yedekleme denemesi özeti')).toBeInTheDocument())
    await act(async () => { await Promise.resolve() })
    const urls = vi.mocked(apiRequest).mock.calls.map(call => String(call[0]))
    expect(urls.some(url => url.includes('/restores'))).toBe(false)
    expect(urls.some(url => url.includes('artifactId=missing'))).toBe(false)
    expect(screen.getByText('Geri yükleme testi', { selector: 'dt' }).closest('div')).toHaveTextContent('Bilinmiyor')
  })

  it('asks for restore tests with the artifact id once the run has an artifact', async () => {
    const run = makeRun({ status: 'Succeeded' })
    run.attempts[0]!.artifacts = [{ id: 'artifact-a', sizeBytes: 4096, replicas: [] } as unknown as BackupArtifact]
    state.query.data = run
    renderDetail()
    await waitFor(() => expect(vi.mocked(apiRequest).mock.calls.some(call => String(call[0]).includes('artifactId=artifact-a'))).toBe(true))
  })
  it('links a missing run back to the run list', () => {
    state.query.data = undefined
    renderDetail()
    const empty = screen.getByText(/Bu yedekleme denemesi bulunamadı/).parentElement!
    expect(within(empty).getByRole('link', { name: 'Yedekleme denemeleri' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
  })

  it('keeps identity and start time in the summary and links attempt outputs to their artifact owner', () => {
    const run = makeRun()
    run.attempts[0]!.artifacts = [{ id: 'artifact-a', sizeBytes: 4096, replicas: [] } as unknown as BackupArtifact]
    state.query.data = run
    renderDetail()
    expect(screen.getByText('Veritabanı').closest('div')).toHaveTextContent('Uygulama')
    expect(screen.getByText('Yedekleme bilgisayarı').closest('div')).toHaveTextContent('SQL ajanı')
    expect(screen.getByText('Başlangıç', { selector: 'dt' }).closest('div')).toHaveTextContent(formatDateTime(run.startedAt))
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    expect(screen.getByText(formatBytes(4096))).toBeInTheDocument()
    expect(screen.queryByText('Uygulama')).not.toBeInTheDocument()
    expect(screen.queryByText('SQL ajanı')).not.toBeInTheDocument()
    expect(screen.queryByText('Yedekleme bilgileri')).not.toBeInTheDocument()
  })

  it('keeps the retry deadline with the recovery notice instead of repeating it in technical details', () => {
    const run = makeRun({ status: 'RetryPending' })
    run.retry.nextAttemptAt = '2026-10-06T10:30:00Z'
    state.query.data = run
    renderDetail()
    expect(screen.getByText(/Otomatik yeniden deneme bekleniyor/)).toHaveTextContent(formatDateTime(run.retry.nextAttemptAt))
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    const details = screen.getByRole('region', { name: 'Yedekleme denemesi ayrıntıları' })
    expect(within(details).queryByText('Sonraki deneme')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })

  it('shows a yellow advisory and historical comparison without treating a successful backup as failed', () => {
    state.query.data = makeRun({ status: 'Succeeded', isSizeAnomaly: true, sizeAnomalyStatus: 'SizeAnomalyWarning', sizeAnomalyBaselineBytes: 5_000_000_000, sizeAnomalyDeviationRatio: -0.5 })
    renderDetail()
    expect(screen.queryByText('Boyut anomalisi')).not.toBeInTheDocument()
    expect(screen.getByText(/Geçmiş ortalama: 5 GB/)).toHaveTextContent('-%50')
    expect(screen.getByText('Yedek başarıyla tamamlandı. Boyut uyarısı yedeği geçersiz kılmaz; beklenmeyen veri değişikliklerini inceleyin.')).toBeInTheDocument()
    expect(screen.getAllByText('Başarılı').length).toBeGreaterThan(0)
    expect(screen.queryByText('Çalıştırma başarısız oldu')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })

  it('distinguishes cold-start metadata from missing measurements', () => {
    state.query.data = makeRun({ status: 'Succeeded', sizeAnomalyStatus: 'BaselinePending' })
    renderDetail()
    expect(screen.getByText('Karşılaştırma için en az 3 önceki başarılı yedek gerekir.')).toBeInTheDocument()
    expect(screen.queryByText('Boyut anomalisi')).not.toBeInTheDocument()
    expect(screen.queryByText(/Geçmiş ortalama:/)).not.toBeInTheDocument()
  })

  it('resets the selected tab and cancellation confirmation when navigating to another run', async () => {
    const router = createMemoryRouter([{ path: '/tenants/:tenantId/backup-runs/:id', element: <BackupDetailPage /> }], { initialEntries: ['/tenants/tenant-a/backup-runs/first'] })
    render(<RouterProvider router={router} />, { wrapper: queryWrapper })
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    fireEvent.click(screen.getByRole('button', { name: 'İptal et' }))
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
    await act(async () => { await router.navigate('/tenants/tenant-a/backup-runs/second') })
    expect(screen.getByRole('tab', { name: 'Özet' })).toHaveAttribute('aria-selected', 'true')
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(state.cancel.mutateAsync).not.toHaveBeenCalled()
  })

  it('uses cooperative cancellation response without prematurely claiming Cancelled', async () => {
    state.cancel.mutateAsync.mockResolvedValue(makeRun({ status: 'CancellationRequested' }))
    renderDetail()
    fireEvent.click(screen.getByRole('button', { name: 'İptal et' }))
    expect(state.cancel.mutateAsync).not.toHaveBeenCalled()
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    await screen.findByText('İptal isteği iletildi. Yedekleme bilgisayarının işlemi durdurması bekleniyor.')
    expect(state.cancel.mutateAsync).toHaveBeenCalledTimes(1)
    expect(screen.queryByText('Yedekleme denemesi iptal edildi.')).not.toBeInTheDocument()
    expect(screen.getAllByText('Çalışıyor').length).toBeGreaterThan(0)
  })

  it('drops the pending-cancellation notice once the agent has acknowledged and the run is Cancelled', async () => {
    state.cancel.mutateAsync.mockResolvedValue(makeRun({ status: 'CancellationRequested' }))
    const view = renderDetail()
    fireEvent.click(screen.getByRole('button', { name: 'İptal et' }))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    await screen.findByText('İptal isteği iletildi. Yedekleme bilgisayarının işlemi durdurması bekleniyor.')
    state.query.data = makeRun({ status: 'Cancelled' })
    view.rerender(<MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>)
    expect(screen.queryByText('İptal isteği iletildi. Yedekleme bilgisayarının işlemi durdurması bekleniyor.')).not.toBeInTheDocument()
  })

  it('offers manual retry even for automatically nonretryable failures', async () => {
    const failed = makeRun({ status: 'Failed', reasonCode: 'PermissionDenied' })
    failed.retry.lastFailureRetryable = false
    state.query.data = failed
    state.retry.mutateAsync.mockResolvedValue(makeRun({ status: 'Pending' }))
    renderDetail()
    expect(within(screen.getByRole('alert')).getByRole('button', { name: 'Bilgileri düzelt' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Yeniden dene' }))
    await screen.findByText('Yeni deneme sıraya alındı.')
    expect(state.retry.mutateAsync).toHaveBeenCalledTimes(1)
  })

  it('sends Fix the details to the job source editor', async () => {
    state.query.data = makeRun({ status: 'Failed', reasonCode: 'PermissionDenied' })
    const router = createMemoryRouter([
      { path: '/tenants/:tenantId/backup-runs/:id', element: <BackupDetailPage /> },
      { path: '/tenants/:tenantId/backup-jobs/:id', element: <p>job editor</p> },
    ], { initialEntries: ['/tenants/tenant-a/backup-runs/run-id'] })
    render(<RouterProvider router={router} />, { wrapper: queryWrapper })
    fireEvent.click(await screen.findByRole('button', { name: 'Bilgileri düzelt' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/tenants/tenant-a/backup-jobs/job-id'))
    expect(router.state.location.search).toBe('?edit=source')
  })

  it('hides manual retry once the retry policy has used every attempt', () => {
    const exhausted = makeRun({ status: 'Failed' })
    exhausted.currentAttemptNumber = exhausted.retry.maxAttempts
    state.query.data = exhausted
    renderDetail()
    expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })

  it('uses centrally mapped 409 reason instead of raw backend errors', () => {
    state.query.data = makeRun({ status: 'Failed' })
    state.retry.error = new ApiError(409, { code: 'retry_not_allowed', reason: 'attempts_exhausted' })
    renderDetail()
    expect(screen.getAllByRole('alert').map((alert) => alert.textContent).join(' ')).toContain(errorMessage(state.retry.error))
    expect(screen.queryByText('unsafe internal exception')).not.toBeInTheDocument()
  })

  it('disables duplicate mutations', () => {
    state.cancel.isPending = true
    renderDetail()
    expect(screen.getByRole('button', { name: 'İletiliyor…' })).toBeDisabled()
  })

  it('shows progress including zero and unknown values, full attempt triggers, and no internal ids', () => {
    const run = makeRun()
    run.attempts[0]!.trigger = 'ManualRetry'
    run.attempts[0]!.progressPercent = 0
    state.query.data = run
    const view = renderDetail()
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    expect(screen.getByText('1. deneme')).toBeInTheDocument()
    expect(screen.getByText('%0')).toBeInTheDocument()
    expect(screen.queryByText('attempt-id')).not.toBeInTheDocument()
    expect(screen.queryByText('run-id')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(screen.getByText('Elle yeniden deneme')).toBeInTheDocument()
    run.attempts[0]!.progressPercent = null
    run.attempts[0]!.trigger = 'AutomaticRetry'
    view.rerender(<MemoryRouter><BackupDetailPage /></MemoryRouter>)
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    expect(screen.getByText('Yüzde bildirilmedi')).toBeInTheDocument()
  })

  it.each(runStatuses)('visibly distinguishes %s with eligible controls', async (status) => {
    state.query.data = makeRun({ status })
    renderDetail()
    const label = { Pending: 'Sırada bekliyor', Leased: /(?:Agent görevi aldı|Yedekleme bilgisayarı görevi aldı)/, Running: 'Çalışıyor', RetryPending: 'Yeniden denenecek', CancellationRequested: 'İptal isteniyor', Succeeded: 'Başarılı', Failed: 'Başarısız', Cancelled: 'İptal edildi', AgentLost: '', Paused: 'Duraklatıldı' }[status]
    if (label) expect(screen.getAllByText(label).length).toBeGreaterThan(0)
    if (['Succeeded', 'Cancelled', 'CancellationRequested'].includes(status)) {
      expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
      expect(screen.queryByRole('button', { name: 'İptal et' })).not.toBeInTheDocument()
    }
    if (status === 'RetryPending') expect(screen.getByText(/Otomatik yeniden deneme bekleniyor/)).toBeInTheDocument()
    if (status === 'CancellationRequested') expect(screen.getByText(/henüz iptal edilmiş değildir/)).toBeInTheDocument()
    await waitFor(() => expect(screen.getByText('Yedekleme denemesi özeti')).toBeInTheDocument())
  })

  it('says what went wrong and what to do in one sentence, with the code only under collapsed technical details', async () => {
    state.query.data = makeRun({ status: 'Failed', reasonCode: 'PermissionDenied' })
    renderDetail()
    const alert = within(screen.getByRole('alert'))
    expect(alert.getByText(/İşlem için gerekli izinler bulunmuyor\./)).toHaveTextContent('Bağlantı bilgilerini kontrol edip düzeltin.')
    expect(screen.queryByText('PermissionDenied')).not.toBeInTheDocument()
    await userEvent.click(alert.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).getByText('PermissionDenied')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Yeniden dene' })).toBeEnabled()
  })

  it('keeps trigger, planned time, attempt counts, engine and the run id under collapsed copyable technical details', async () => {
    state.query.data = makeRun({ scheduledFor: '2026-10-06T09:59:00Z' })
    renderDetail()
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    const region = screen.getByRole('region', { name: 'Yedekleme denemesi ayrıntıları' })
    expect(screen.queryByText('run-id')).not.toBeInTheDocument()
    expect(screen.queryByText('Elle başlatıldı')).not.toBeInTheDocument()
    await userEvent.click(within(region).getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    for (const label of ['Yedekleme denemesi kimliği', 'Planlanan zaman', 'Deneme sayısı', 'Veritabanı motoru']) expect(details.getByText(`${label}:`)).toBeInTheDocument()
    expect(details.getAllByText('Tetikleyici:').length).toBeGreaterThan(0)
    expect(details.getByText('run-id')).toBeInTheDocument()
    expect(details.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
    expect(details.getAllByText('Elle başlatıldı').length).toBeGreaterThan(0)
    expect(screen.queryByRole('tab', { name: 'Zamanlama ve politika' })).not.toBeInTheDocument()
  })

  it('pausing and cancelling are separate: cancel never sends a pause and never offers to resume', async () => {
    state.cancel.mutateAsync.mockResolvedValue(makeRun({ status: 'CancellationRequested' }))
    const view = renderDetail()
    fireEvent.click(screen.getByRole('button', { name: 'İptal et' }))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    await screen.findByText('İptal isteği iletildi. Yedekleme bilgisayarının işlemi durdurması bekleniyor.')
    expect(state.cancel.mutateAsync).toHaveBeenCalledTimes(1)
    expect(state.pause.mutateAsync).not.toHaveBeenCalled()
    expect(state.resume.mutateAsync).not.toHaveBeenCalled()
    state.query.data = makeRun({ status: 'CancellationRequested' })
    view.rerender(<MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>)
    expect(screen.queryByRole('button', { name: 'Devam et' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Duraklat' })).not.toBeInTheDocument()
  })

  it('a paused run can be resumed or cancelled, each through its own request', async () => {
    state.query.data = makeRun({ status: 'Paused', pauseReason: 'Operator' })
    state.resume.mutateAsync.mockResolvedValue(makeRun({ status: 'Pending' }))
    renderDetail()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et' }))
    await waitFor(() => expect(state.resume.mutateAsync).toHaveBeenCalledTimes(1))
    expect(state.cancel.mutateAsync).not.toHaveBeenCalled()
    expect(screen.getByRole('button', { name: 'İptal et' })).toBeEnabled()
  })

  it('has the six detail tabs and exactly one technical details section', () => {
    state.query.data = makeRun({ status: 'Succeeded' })
    renderDetail()
    for (const name of ['Özet', 'Denemeler', 'Kopyalar', 'Dosya işlemleri', 'Geri yükleme testi', 'Teknik ayrıntılar']) expect(screen.getByRole('tab', { name: new RegExp(`^${name}`) })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    expect(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' })).toHaveLength(1)
  })

  it('shows result, integrity, verified copies and restore test as separate facts', () => {
    const run = makeRun({ status: 'Succeeded' })
    run.attempts[0]!.artifacts = [{ id: 'artifact-a', sizeBytes: 4096, replicas: [], state: 'Available', replication: { requiredVerifiedReplicas: 2, verifiedReplicas: 1, destinationCount: 2, status: 'InsufficientReplicas', policySatisfied: false, destinations: [] } } as unknown as BackupArtifact]
    state.query.data = run
    renderDetail()
    const labels = screen.getAllByRole('term').map((term) => term.textContent)
    for (const label of ['Yedek sonucu', 'Bütünlük', 'Doğrulanmış kopyalar', 'Geri yükleme testi']) expect(labels).toContain(label)
    expect(screen.getByText('1 / 2 doğrulanmış kopya')).toBeInTheDocument()
  })

  it('shows the loading and failed states', () => {
    state.query.data = undefined
    state.query.isPending = true
    const view = renderDetail()
    expect(screen.getByRole('status', { name: 'Yükleniyor' })).toBeInTheDocument()
    state.query.isPending = false
    state.query.error = new Error('down')
    view.rerender(<MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>)
    expect(screen.getByText('Veriler alınamadı')).toBeInTheDocument()
    state.query.error = null
  })

  it('has no accessibility violations', async () => {
    const { container } = renderDetail()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })

  it('shows file permission wording, guidance, source labels, single retry button, and unreadable path for a failed file backup', async () => {
    const base = makeRun()
    state.query.data = makeRun({
      status: 'Failed',
      reasonCode: 'FileAccessDenied',
      failureDetail: 'secret.txt',
      configuration: { ...base.configuration, engine: 'file-system', database: 'Belgeler' },
      attempts: [{ ...base.attempts[0]!, status: 'Failed', reasonCode: 'FileAccessDenied', failureDetail: 'secret.txt' }],
    })
    const { container } = renderDetail()
    const alert = within(screen.getByRole('alert'))
    expect(alert.getByText(/Yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı\./)).toBeInTheDocument()
    expect(alert.getByText(/Yedekleme bilgisayarında bu dosya veya klasörün okuma izinlerini kontrol edin\./)).toBeInTheDocument()
    expect(alert.getByText('Okunamayan dosya veya klasör: secret.txt')).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Yeniden dene' })).toHaveLength(1)
    expect(screen.getByText('Kaynak').closest('div')).toHaveTextContent('Belgeler')
    expect(screen.queryByText('Veritabanı')).not.toBeInTheDocument()
    expect(screen.queryByText(/SQL Server/i)).not.toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    expect(screen.getByText('Okunamayan dosya veya klasör: secret.txt')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    const region = screen.getByRole('region', { name: 'Yedekleme denemesi ayrıntıları' })
    await userEvent.click(within(region).getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText('Kaynak türü:')).toBeInTheDocument()
    expect(details.queryByText('Veritabanı motoru:')).not.toBeInTheDocument()
  })

  it('uses file-backup staging wording without SQL Server in summary, attempts and retry pending', async () => {
    const base = makeRun()
    state.query.data = makeRun({
      status: 'Failed',
      reasonCode: 'StagingInvalid',
      configuration: { ...base.configuration, engine: 'file-system', database: 'Belgeler' },
      attempts: [{ ...base.attempts[0]!, status: 'Failed', reasonCode: 'StagingInvalid' }],
    })
    const { container, unmount } = renderDetail()
    expect(screen.getByText(/Yedekleme programının geçici klasörüne yazılamadı\./)).toBeInTheDocument()
    expect(screen.queryByText(/SQL Server/i)).not.toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
    fireEvent.click(screen.getByRole('tab', { name: /^Denemeler/ }))
    expect(screen.getByText(/Yedekleme programının geçici klasörüne yazılamadı\./)).toBeInTheDocument()
    expect(screen.queryByText(/SQL Server/i)).not.toBeInTheDocument()
    unmount()

    state.query.data = makeRun({
      status: 'RetryPending',
      configuration: { ...base.configuration, engine: 'file-system', database: 'Belgeler' },
      retry: { ...base.retry, lastFailureCode: 'StagingInvalid', nextAttemptAt: '2026-10-06T10:30:00Z' },
    })
    renderDetail()
    expect(screen.getByText(/Yedekleme programının geçici klasörüne yazılamadı\./)).toBeInTheDocument()
    expect(screen.queryByText(/SQL Server/i)).not.toBeInTheDocument()
  })

  it('renders only one retry button in the header for a failed run even when retryable', () => {
    state.query.data = makeRun({ status: 'Failed', reasonCode: 'InternalError' })
    renderDetail()
    expect(screen.getAllByRole('button', { name: 'Yeniden dene' })).toHaveLength(1)
    expect(within(screen.getByRole('alert')).queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })
})

it('shows the run in the content header breadcrumb with the history list as its ancestor', () => {
  renderDetail()
  const nav = screen.getByRole('navigation', { name: 'Sayfa yolu' })
  expect(within(nav).getByRole('link', { name: 'Yedekleme denemeleri' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
  expect(within(nav).getByText('Günlük SQL yedeği')).toHaveAttribute('aria-current', 'page')
})
it('offers one restore button at the resolver end time for a backup in a chain', () => {
  setViewport(true)
  restoreState.chained = true
  restoreState.resolution = {
    paths: [{ chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'Uygulama', databaseFamilyId: 'family-1',
      kind: 'LogBacked', earliestAt: '2026-10-06T08:00:00Z', latestAt: '2026-10-06T10:35:00Z',
      latestIsConservative: false, memberCount: 2, brokenReason: null, members: [
        { artifactId: 'artifact-log', backupType: 'TransactionLog', ordinal: 2, at: '2026-10-06T10:40:00Z', firstLsn: 10, lastLsn: 20,
          lastValidRestoreTime: '2026-10-06T10:35:00Z', hasBulkLoggedData: false },
      ], points: [], excludedRanges: [], ranges: [{ earliestAt: '2026-10-06T08:00:00Z', latestAt: '2026-10-06T10:35:00Z' }] }],
    target: null, restoreOnlyByDownload: false,
  }
  const artifact: BackupArtifact = {
    id: 'artifact-log', backupType: 'TransactionLog', databaseName: 'Uygulama', state: 'Available',
    sizeBytes: 850000, sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-06T11:35:07Z', acceptedAt: '2026-10-06T11:35:07Z',
    retentionExpiresAt: null, retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: 'run-id', jobId: 'job-id', attemptId: 'attempt-id', cancelDeleteAllowed: true,
    lastValidRestoreTime: '2026-10-06T11:35:07Z',
    replicas: [{ id: 'replica-1', storageProvider: 'central', storageTarget: 'default',
      key: 'test-key', sizeBytes: 850000, checksum: 'sha256-test', checksumAlgorithm: 'sha256', createdAt: '2026-10-06T11:35:07Z',
      status: 'Available', verificationState: 'Verified', verificationMethod: 'Checksum', usable: true, verifiedAt: '2026-10-06T11:36:00Z',
      deleteAttempts: 0, deletionExecutor: 'agent-a', waitingForAgent: false }],
  }
  const base = makeRun()
  state.query.data = makeRun({ status: 'Succeeded', backupType: 'mssql-log',
    chain: { id: 'chain-1', admissionState: 'Active', brokenReason: null, members: [] },
    attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [artifact] }] })
  renderDetail()
  expect(screen.getAllByRole('link', { name: 'Geri yükle' })).toHaveLength(1)
  expect(screen.getByRole('link', { name: 'Geri yükle' }))
    .toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-id/restore?at=2026-10-06T10%3A35%3A00Z')
})

describe('run detail backup type and chain', () => {
  const chainId = 'chain-11111111-1111-4111-8111-111111111111'
  const member = (runId: string, backupType: string, createdAt: string) => ({
    runId, artifactId: `artifact-${runId}`, backupType, createdAt, sizeBytes: 1024, firstLsn: 1000, lastLsn: 2000,
  })
  const members = [
    member('run-full', 'Full', '2026-10-06T09:00:00Z'),
    member('run-diff', 'Differential', '2026-10-06T10:00:00Z'),
    member('run-log-1', 'TransactionLog', '2026-10-06T10:15:00Z'),
    member('run-log-2', 'TransactionLog', '2026-10-06T10:30:00Z'),
    member('run-log-3', 'TransactionLog', '2026-10-06T10:45:00Z'),
  ]
  const chain = { id: chainId, admissionState: 'Active', brokenReason: null, members }
  const factValue = (label: string) => within(within(screen.getByRole('region', { name: 'Yedekleme denemesi özeti' })).getByText(label).parentElement!).getByRole('definition')

  it('shows the chain state and opens the shared chain table from the summary', () => {
    state.query.data = makeRun({ id: 'run-log-3', backupType: 'TransactionLog', status: 'Succeeded', chain })
    renderDetail()
    expect(factValue('Zincir')).toHaveTextContent('Kesintisiz')
    expect(screen.getByRole('tab', { name: 'Zincir' })).toBeInTheDocument()
    expect(screen.queryByText(/Her satır aynı zincirin/)).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Zinciri göster' }))
    expect(screen.getByRole('table', { name: 'Zincirdeki yedekler' })).toBeInTheDocument()
    expect(screen.getByText(/Zincir, birlikte geri yüklenen yedeklerden oluşur/)).toBeInTheDocument()
    expect(screen.queryByText('Yedek sonucu')).not.toBeInTheDocument()
    expect(screen.getAllByText('1,02 KB').length).toBe(5)
    expect(screen.getAllByRole('link', { name: 'Yedeği aç' }).map(link => link.getAttribute('href'))).toContain('/tenants/tenant-a/backup-runs/run-log-3')
    expect(screen.getAllByRole('link', { name: 'Yedeği aç' })).toHaveLength(5)
    expect(screen.queryByText(chainId)).not.toBeInTheDocument()
    expect(screen.queryByText(/1000 - 2000/)).not.toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Yedek türü' })[0]!).toBeInTheDocument()
  })

  it.each([['Full', 'Tam yedek'], ['Differential', 'Fark yedeği'], ['TransactionLog', 'İşlem günlüğü yedeği']] as const)('names the %s backup type on the run detail', (backupType, label) => {
    state.query.data = makeRun({ backupType, status: 'Succeeded', chain })
    renderDetail()
    expect(factValue('Yedek türü')).toHaveTextContent(label)
    expect(factValue('Zincir')).toHaveTextContent('Kesintisiz')
  })

  it('pages two hundred chain members and filters by type', () => {
    const many = Array.from({ length: 200 }, (_, index) => member(`run-${index}`, index === 0 ? 'Full' : 'TransactionLog', `2026-10-06T${String(Math.floor(index / 60) + 8).padStart(2, '0')}:${String(index % 60).padStart(2, '0')}:00Z`))
    state.query.data = makeRun({ id: 'run-0', backupType: 'Full', status: 'Succeeded', chain: { id: chainId, admissionState: 'Active', brokenReason: null, members: many } })
    renderDetail()
    fireEvent.click(screen.getByRole('button', { name: 'Zinciri göster' }))
    expect(screen.getByRole('table', { name: 'Zincirdeki yedekler' })).toBeInTheDocument()
    expect(within(screen.getByRole('table', { name: 'Zincirdeki yedekler' })).getAllByRole('row')).toHaveLength(11)
    expect(screen.getByText(/200/)).toBeInTheDocument()
    fireEvent.click(screen.getAllByRole('button', { name: 'Yedek türü' })[0]!)
    fireEvent.click(screen.getByRole('button', { name: 'Tam yedek' }))
    expect(within(screen.getByRole('table', { name: 'Zincirdeki yedekler' })).getAllByRole('row')).toHaveLength(2)
  })

  it('explains a closed chain in the chain tab', () => {
    state.query.data = makeRun({ id: 'run-full', backupType: 'Full', status: 'Succeeded', chain: { id: chainId, admissionState: 'Closed', brokenReason: null, members: members.slice(0, 1) } })
    renderDetail()
    expect(factValue('Zincir')).toHaveTextContent('Kapandı')
    fireEvent.click(screen.getByRole('button', { name: 'Zinciri göster' }))
    expect(screen.getByText(/Yeni bir tam yedek sonraki zinciri başlattı; bu zincir kapandı\./)).toBeInTheDocument()
  })

  it('keeps only this backup LSN range and the chain id under collapsed technical details', async () => {
    const own = member('run-full', 'Full', '2026-10-06T09:00:00Z')
    const other = { ...member('run-other', 'TransactionLog', '2026-10-06T10:00:00Z'), firstLsn: 9000, lastLsn: 9999 }
    state.query.data = makeRun({ id: 'run-full', backupType: 'Full', status: 'Succeeded', chain: { id: chainId, admissionState: 'Active', brokenReason: null, members: [own, other] } })
    renderDetail()
    expect(factValue('Yedek türü')).toHaveTextContent('Tam yedek')
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    const region = screen.getByRole('region', { name: 'Yedekleme denemesi ayrıntıları' })
    await userEvent.click(within(region).getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText(`${chainId}`)).toBeInTheDocument()
    expect(details.getByText('1000 - 2000')).toBeInTheDocument()
    expect(details.queryByText('9000 - 9999')).not.toBeInTheDocument()
  })

  it('shows the ChainBroken reason once without retry or chain for a failed run', async () => {
    state.query.data = makeRun({ id: 'run-log-3', backupType: 'TransactionLog', status: 'Failed', reasonCode: 'ChainBroken', chain: null })
    const { container } = renderDetail()
    expect(screen.getAllByText('Bu yedeğin zinciri koptu, bu yüzden yedek saklanmadı. Yeni bir tam yedek alın.')).toHaveLength(1)
    expect(screen.getAllByRole('alert')).toHaveLength(1)
    expect(screen.queryByText('ChainBroken')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
    expect(screen.queryByRole('tab', { name: 'Zincir' })).not.toBeInTheDocument()
    expect(screen.queryByText('Koptu')).not.toBeInTheDocument()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })
})

it('labels the artifact expiry date as the earliest automatic deletion', async () => {
  const base = makeRun()
  const artifact: BackupArtifact = {
    id: 'artifact-1', backupType: 'Full', state: 'Available', sizeBytes: 1024,
    sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-05T10:00:00Z', acceptedAt: '2026-10-05T10:02:00Z',
    retentionExpiresAt: '2026-11-05T10:02:00Z', retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: 'run-id', jobId: 'job-id', attemptId: 'attempt-id', cancelDeleteAllowed: false,
    replicas: [],
  }
  state.query.data = makeRun({ status: 'Succeeded', attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [artifact] }] })
  const { container } = renderDetail()
  expect(screen.getByText('En erken otomatik silinme')).toBeInTheDocument()
  expect(screen.getByText(formatDateTime('2026-11-05T10:02:00Z'))).toBeInTheDocument()
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
  expect(result.violations).toEqual([])
})

describe('run detail retention facts', () => {
  const artifact = (patch: Partial<BackupArtifact> = {}): BackupArtifact => ({
    id: 'artifact-1', backupType: 'Full', state: 'Available', sizeBytes: 1024,
    sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-05T10:00:00Z', acceptedAt: '2026-10-05T10:02:00Z',
    retentionExpiresAt: '2026-11-05T10:02:00Z', retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: 'run-id', jobId: 'job-id', attemptId: 'attempt-id', cancelDeleteAllowed: false,
    replicas: [{ id: 'replica-1', storageProvider: 'local', storageTarget: 'default', key: 'k', sizeBytes: 1024,
      checksum: 'sha256-test', checksumAlgorithm: 'sha256', createdAt: '2026-10-05T10:00:00Z',
      status: 'Available', verificationState: 'Verified', verificationMethod: 'ReadBack', usable: true,
      verifiedAt: '2026-10-05T10:01:00Z', deleteAttempts: 0, deletionExecutor: 'agent-a', waitingForAgent: false }],
    ...patch,
  })
  const withArtifact = (value: BackupArtifact) => {
    const base = makeRun()
    state.query.data = makeRun({ status: 'Succeeded', attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [value] }] })
  }
  const factValue = (label: string) => within(within(screen.getByRole('region', { name: 'Yedekleme denemesi özeti' })).getByText(label).parentElement!).getByRole('definition')
  const snapshot = { enabled: true, keepForSeconds: 365 * 86400, deleteGracePeriodSeconds: 86400 }

  it('says automatic deletion is off instead of the run snapshot when retention is off', () => {
    const base = makeRun()
    state.query.data = makeRun({
      status: 'Succeeded', retention: snapshot,
      attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [artifact({ retentionExpiresAt: null })] }],
    })
    renderDetail()
    expect(factValue('En erken otomatik silinme')).toHaveTextContent('Otomatik silme kapalı')
    expect(screen.queryByText('8760 sa 0 dk 0 sn')).not.toBeInTheDocument()
  })

  it('names the technical retention rows as settings from the time of the backup', async () => {
    withArtifact(artifact({ retentionExpiresAt: null }))
    state.query.data = { ...state.query.data!, retention: snapshot }
    renderDetail()
    fireEvent.click(screen.getByRole('tab', { name: 'Teknik ayrıntılar' }))
    const region = screen.getByRole('region', { name: 'Yedekleme denemesi ayrıntıları' })
    await userEvent.click(within(region).getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).getByText(/Saklama \(yedekleme sırasındaki ayar\)/)).toBeInTheDocument()
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).getByText(/Silme bekleme süresi \(yedekleme sırasındaki ayar\)/)).toBeInTheDocument()
  })

  it('shows protection for a pinned backup instead of a deletion date', () => {
    withArtifact(artifact({ retentionPinnedAt: '2026-10-05T10:02:00Z', retentionExpiresAt: null }))
    renderDetail()
    expect(factValue('Otomatik silme koruması')).toHaveTextContent(`Etkin · ${formatDateTime('2026-10-05T10:02:00Z')}`)
    expect(screen.queryByText('Otomatik silme kapalı')).not.toBeInTheDocument()
  })

  it('shows the deleted state for a fully deleted backup', () => {
    withArtifact(artifact({ state: 'Deleted', retentionExpiresAt: null }))
    renderDetail()
    expect(factValue('Durum')).toHaveTextContent('Silindi')
    expect(screen.queryByText('Otomatik silme kapalı')).not.toBeInTheDocument()
  })

  it('shows a dash for an unsuccessful attempt with no backup', () => {
    state.query.data = makeRun({ status: 'Failed', retention: snapshot })
    renderDetail()
    expect(factValue('Saklama')).toHaveTextContent('-')
    expect(screen.queryByText('Otomatik silme kapalı')).not.toBeInTheDocument()
  })

  it.each([
    ['Unverified', 'Unverified'],
    ['DeletePending', 'DeletePending'],
  ] as const)('shows a dash for %s without a verified copy', (state, replicaStatus) => {
    withArtifact(artifact({ state, retentionExpiresAt: null,
      replicas: [{ id: 'replica-1', storageProvider: 'local', storageTarget: 'default', key: 'k', sizeBytes: 1024,
        checksum: 'sha256-test', checksumAlgorithm: 'sha256', createdAt: '2026-10-05T10:00:00Z',
        status: replicaStatus, verificationState: 'Unverified', verificationMethod: 'None', usable: false,
        verifiedAt: null, deleteAttempts: 0, deletionExecutor: 'agent-a', waitingForAgent: false }] }))
    renderDetail()
    expect(factValue('En erken otomatik silinme')).toHaveTextContent('-')
    expect(screen.queryByText('Otomatik silme kapalı')).not.toBeInTheDocument()
  })
})

describe('artifact retention card', () => {
  const artifact = (patch: Partial<BackupArtifact> = {}): BackupArtifact => ({
    id: 'artifact-1', backupType: 'Full', state: 'Available', sizeBytes: 1024,
    sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-05T10:00:00Z', acceptedAt: '2026-10-05T10:02:00Z',
    retentionExpiresAt: '2026-11-05T10:02:00Z', retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: 'run-id', jobId: 'job-id', attemptId: 'attempt-id', cancelDeleteAllowed: false,
    replicas: [{ id: 'replica-1', storageProvider: 'local', storageTarget: 'default', key: 'k', sizeBytes: 1024,
      checksum: 'sha256-test', checksumAlgorithm: 'sha256', createdAt: '2026-10-05T10:00:00Z',
      status: 'Available', verificationState: 'Verified', verificationMethod: 'ReadBack', usable: true,
      verifiedAt: '2026-10-05T10:01:00Z', deleteAttempts: 0, deletionExecutor: 'agent-a', waitingForAgent: false }],
    ...patch,
  })
  const settingValue = (label: string) => within(within(screen.getByRole('region', { name: 'Saklama ve silme' })).getByText(label).parentElement!).getByRole('definition')
  const renderCard = (value: BackupArtifact) => {
    const base = makeRun()
    state.query.data = makeRun({ status: 'Succeeded', attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [value] }] })
    renderDetail()
    fireEvent.click(screen.getByRole('tab', { name: 'Dosya işlemleri' }))
  }

  it('shows the date when automatic deletion is scheduled', () => {
    renderCard(artifact())
    expect(settingValue('En erken otomatik silinme')).toHaveTextContent(formatDateTime('2026-11-05T10:02:00Z'))
  })

  it('shows a dash for a pinned backup because its protection has its own row', () => {
    renderCard(artifact({ retentionPinnedAt: '2026-10-05T10:02:00Z', retentionExpiresAt: null }))
    expect(settingValue('En erken otomatik silinme')).toHaveTextContent('-')
    expect(settingValue('Otomatik silme koruması')).toHaveTextContent(`Etkin · ${formatDateTime('2026-10-05T10:02:00Z')}`)
  })

  it('shows the deleted state for a fully deleted backup', () => {
    renderCard(artifact({ state: 'Deleted', retentionExpiresAt: null }))
    expect(settingValue('En erken otomatik silinme')).toHaveTextContent('Silindi')
  })

  it('shows a dash for an artifact without a verified copy', () => {
    renderCard(artifact({ state: 'Unverified', retentionExpiresAt: null,
      replicas: [{ ...artifact().replicas[0]!, verificationState: 'Unverified', verificationMethod: 'None', usable: false, verifiedAt: null, status: 'DeletePending' }] }))
    expect(settingValue('En erken otomatik silinme')).toHaveTextContent('-')
  })

  it('says automatic deletion is off when retention is disabled', () => {
    renderCard(artifact({ retentionExpiresAt: null }))
    expect(settingValue('En erken otomatik silinme')).toHaveTextContent('Otomatik silme kapalı')
  })
})
it('shows the skipped-files badge, list and files-tab notice with no accessibility violations', async () => {
  state.query.data = makeRun({ status: 'Succeeded', skippedFiles: { count: 3, items: [{ path: 'docs/lock.bin', reason: 'Locked' }] } })
  const view = renderDetail()
  expect(screen.getByText('Uyarılı')).toBeInTheDocument()
  expect(screen.getAllByText('3 dosya alınamadı').length).toBeGreaterThan(0)
  expect(screen.getByText('docs/lock.bin - Başka bir program kullanıyor')).toBeInTheDocument()
  expect((await axe.run(view.container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
})

describe('Dosyalar tab for file backups', () => {
  const fileArtifact = (provider = 'central'): BackupArtifact => ({
    id: 'artifact-file-1', backupType: 'Full', state: 'Available', sizeBytes: 4096,
    sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-05T10:00:00Z', acceptedAt: '2026-10-05T10:02:00Z',
    retentionExpiresAt: null, retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: 'run-id', jobId: 'job-id', attemptId: 'attempt-id', cancelDeleteAllowed: false,
    replicas: [{
      id: 'replica-1', storageProvider: provider, storageTarget: 'default', key: 'k', sizeBytes: 4096,
      checksum: 'sha256-test', checksumAlgorithm: 'sha256', createdAt: '2026-10-05T10:00:00Z',
      status: 'Available', verificationState: 'Verified', verificationMethod: 'ReadBack', usable: true,
      verifiedAt: '2026-10-05T10:01:00Z', deleteAttempts: 0, deletionExecutor: 'Backend', waitingForAgent: false,
    }],
  })

  it('hides the Dosyalar tab for database backups', () => {
    state.query.data = makeRun({ status: 'Succeeded' })
    renderDetail()
    expect(screen.queryByRole('tab', { name: 'Dosyalar' })).not.toBeInTheDocument()
  })

  it('places Dosyalar directly after Özet for file backups and shows customer-storage notice for non-central copies', async () => {
    const base = makeRun({ status: 'Succeeded' })
    state.query.data = {
      ...base,
      configuration: { ...base.configuration, engine: 'file-system' },
      attempts: [{ ...base.attempts[0]!, status: 'Succeeded', artifacts: [fileArtifact('s3')] }],
    }
    const { container } = renderDetail()
    const tabs = screen.getAllByRole('tab')
    expect(tabs[0]).toHaveTextContent('Özet')
    expect(tabs[1]).toHaveTextContent('Dosyalar')
    fireEvent.click(tabs[1]!)
    expect(await screen.findByText('Tek tek dosyalar yalnızca merkezi depolamadaki yedeklerde görüntülenebilir.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Tüm yedeği indir' })).toBeInTheDocument()
    const results = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(results.violations).toEqual([])
  })
})
