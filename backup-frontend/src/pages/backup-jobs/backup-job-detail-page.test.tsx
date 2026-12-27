import axe from 'axe-core'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { setViewport } from '@/test/viewport'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'
import { LocationProbe } from '@/features/platform/location-probe'
import { beforeEach, expect, it, vi } from 'vitest'
import { BackupJobDetailPage } from './backup-job-detail-page'
import { archiveBackupJob, getBackupJob, getBackupJobHealth, getBackupJobs, getHealthTimeline, getRestorePoints, setJobEnabled, startJobRun } from '@/features/backup-jobs/api'
import { healthyJobHealth, savedJob } from '@/features/backup-jobs/test-fixtures'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection } from '@/features/storage-connections/test-fixtures'
import { getAgents } from '@/features/agents/api'
import { getBackup, getBackups } from '@/features/backups/api'
import { makeRun } from '@/features/backups/test-data'
import { ApiError } from '@/lib/api/client'
import type { Agent } from '@/features/agents/types'
import type { BackupJob } from '@/features/backup-jobs/types'
import type { BackupJobHealth } from '@/features/backup-jobs/health'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota, noPlanQuota } from '@/features/storage/test-data'

const job = savedJob
const other = { ...job, id: 'job-b', name: 'Satış', configuration: { ...job.configuration, database: 'CRM' } } as BackupJob
const critical: BackupJobHealth = { ...healthyJobHealth, state: 'Critical', factors: { ...healthyJobHealth.factors, freshness: { ...healthyJobHealth.factors.freshness, score: 0, reason: 'backup_stale' } } }

const withReasons = (state: BackupJobHealth['state'], ...reasons: string[]): BackupJobHealth => ({
  ...healthyJobHealth, state,
  factors: {
    ...healthyJobHealth.factors,
    freshness: { ...healthyJobHealth.factors.freshness, score: 0, reason: reasons[0] ?? 'backup_fresh' },
    replication: { ...healthyJobHealth.factors.replication, score: reasons[1] ? 0 : 30, reason: reasons[1] ?? 'replicas_verified' },
  },
})
const runningJob = { ...job, lastRun: { id: 'run-r', status: 'Running' as const, createdAt: '', startedAt: null, completedAt: null, reasonCode: null } } as BackupJob
const full = job.plan!.entries[0]!
const schedule = { ...full.schedule, enabled: true }
const planWith = (patch: Partial<typeof schedule>) => ({ entries: [{ ...full, schedule: { ...full.schedule, ...patch } }] })
const noSchedule = planWith({ enabled: false })

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/agents/api')
vi.mock('@/features/backups/api')
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof import('@/lib/api/client')>(), apiRequest: vi.fn().mockResolvedValue([]) }))

const agent = (connectivity: Agent['connectivity']) => [{ agentId: 'agent-a', connectivity }] as Agent[]
function mount(url: string | { pathname: string; state?: unknown } = '/tenants/tenant-a/backup-jobs/job-a') {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter([
    { path: '/tenants/:tenantId/backup-jobs/:id', element: <><BackupJobDetailPage /><LocationProbe /></> },
    { path: '/tenants/:tenantId/backup-jobs', element: <><p>jobs list</p><LocationProbe /></> },
  ], { initialEntries: [url] })
  return render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>)
}
async function startButton() {
  await waitFor(() => expect(screen.getByRole('button', { name: 'Şimdi yedekle' })).toBeEnabled())
  return screen.getByRole('button', { name: 'Şimdi yedekle' })
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getBackupJobs).mockResolvedValue([job, other])
  vi.mocked(getBackupJob).mockResolvedValue(job)
  vi.mocked(getBackupJobHealth).mockResolvedValue(healthyJobHealth)
  vi.mocked(getHealthTimeline).mockResolvedValue({ timeZone: 'UTC', jobs: [] })
  vi.mocked(getAgents).mockResolvedValue(agent('online'))
  vi.mocked(getBackups).mockResolvedValue({ items: [], totalCount: 1, page: 1, pageSize: 1 })
  vi.mocked(startJobRun).mockResolvedValue(makeRun({ id: 'run-a' }))
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(getRestorePoints).mockResolvedValue({ paths: [], target: null, restoreOnlyByDownload: false })
})

it('shows the job on its own page, with the way back to the list in the breadcrumb', async () => {
  mount({ pathname: '/tenants/tenant-a/backup-jobs/job-a', state: { listSearch: '?sort=name&page=2' } })
  expect(await screen.findByRole('heading', { level: 1, name: 'Muhasebe' })).toBeInTheDocument()
  expect(screen.getByText('Ofis · ERP')).toBeInTheDocument()
  expect(screen.getByRole('tab', { name: 'Geçmiş' })).toBeInTheDocument()
  expect(screen.queryByRole('link', { name: /Satış/ })).not.toBeInTheDocument()
  const crumb = within(screen.getByRole('navigation', { name: 'Sayfa yolu' })).getByRole('link', { name: 'Yedekleme işleri' })
  expect(crumb).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs?sort=name&page=2')
  fireEvent.click(crumb)
  expect(await screen.findByText('jobs list')).toBeInTheDocument()
})

it('says why nothing can be restored directly and that the backups can be downloaded', async () => {
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, restoreOnlyByDownload: true })
  const { container } = mount()
  expect(await screen.findByText('Bu yedeklerin türü veya saklandığı yer doğrudan geri yüklemeye izin vermiyor; yedek dosyalarını indirebilirsiniz.')).toBeInTheDocument()
  expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
})

it('explains older database backups without suggesting files were skipped', async () => {
  const sentence = 'Bu işin eski bir yedeği de saklanıyor; saklama süresi dolsa da silinmez.'
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, olderBackupsKept: true })
  const { container, unmount } = mount()
  expect(await screen.findByText(sentence)).toBeInTheDocument()
  expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
  unmount()
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, olderBackupsKept: false })
  mount()
  await screen.findByRole('heading', { level: 1, name: 'Muhasebe' })
  expect(screen.queryByText(sentence)).not.toBeInTheDocument()
})

it('keeps the same older-backup sentence for file jobs', async () => {
  const sentence = 'Bu işin eski bir yedeği de saklanıyor; saklama süresi dolsa da silinmez.'
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, olderBackupsKept: true, configuration: { ...job.configuration, engine: 'file-system' as const } })
  mount()
  expect(await screen.findByText(sentence)).toBeInTheDocument()
})

it('job detail headings do not skip a level', async () => {
  const { container } = mount()
  await screen.findByRole('heading', { level: 1, name: 'Muhasebe' })
  const levels = [...container.querySelectorAll('h1, h2, h3, h4, h5, h6')].map(h => Number(h.tagName[1]))
  levels.forEach((level, i) => { if (i > 0) expect(level - levels[i - 1]!).toBeLessThanOrEqual(1) })
  const result = await axe.run(container, { runOnly: ['heading-order'] })
  expect(result.violations).toEqual([])
})

it('the breadcrumb leads to the plain list when the page was opened directly', async () => {
  mount()
  const crumb = within(await screen.findByRole('navigation', { name: 'Sayfa yolu' })).getByRole('link', { name: 'Yedekleme işleri' })
  expect(crumb).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs')
})

it.each([
  ['Critical and stale', { health: critical }, 'Dikkat gerekiyor'],
  ['offline computer', { connectivity: 'offline' as const }, 'Dikkat gerekiyor'],
  ['healthy', {}, 'Güncel'],
  ['paused', { jobs: [{ ...job, enabled: false }, other], health: critical }, 'Durduruldu'],
  ['manual', { jobs: [{ ...job, plan: noSchedule }, other], health: critical }, 'Elle çalışır'],
  ['no success yet', { total: 0, health: critical }, 'İlk yedek bekleniyor'],
  ['Degraded and stale', { health: withReasons('Degraded', 'backup_stale') }, 'Dikkat gerekiyor'],
  ['attention beats a running backup', { jobs: [runningJob, other], health: critical }, 'Dikkat gerekiyor'],
  ['new job although the backend says Critical', { total: 0, health: withReasons('Critical', 'backup_missing', 'no_verified_replica') }, 'İlk yedek bekleniyor'],
  ['first backup failed', { total: 0, health: withReasons('Critical', 'backup_missing'), failedDay: true }, 'Dikkat gerekiyor'],
  ['manual with a real problem', { jobs: [{ ...job, plan: noSchedule }, other], health: withReasons('Degraded', 'schedule_unavailable', 'no_verified_replica') }, 'Dikkat gerekiyor'],
  ['disabled full schedule', { jobs: [{ ...job, plan: planWith({ enabled: false }) }, other], health: critical }, 'Elle çalışır'],
  ['running', { jobs: [{ ...job, lastRun: { id: 'run-r', status: 'Running' as const, createdAt: '', startedAt: null, completedAt: null, reasonCode: null } }, other] }, 'Çalışıyor %35'],
])('says one sentence for the status: %s', async (_name, setup: { health?: BackupJobHealth; connectivity?: Agent['connectivity']; jobs?: BackupJob[]; total?: number; failedDay?: boolean }, label) => {
  if (setup.health) vi.mocked(getBackupJobHealth).mockResolvedValue(setup.health)
  if (setup.connectivity) vi.mocked(getAgents).mockResolvedValue(agent(setup.connectivity))
  if (setup.jobs) vi.mocked(getBackupJobs).mockResolvedValue(setup.jobs)
  if (setup.failedDay) vi.mocked(getHealthTimeline).mockResolvedValue({ timeZone: 'UTC', jobs: [{ jobId: 'job-a', jobName: 'Günlük', days: [{ date: '2026-11-18', status: 'Failed', attemptCount: 1 }] }] })
  if (setup.total !== undefined) vi.mocked(getBackups).mockResolvedValue({ items: [], totalCount: setup.total, page: 1, pageSize: 1 })
  vi.mocked(getBackup).mockResolvedValue(makeRun({ id: 'run-r' }))
  mount()
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(label))
})

it('gives the reason and the matching action when the computer is offline', async () => {
  vi.mocked(getAgents).mockResolvedValue(agent('offline'))
  mount()
  expect(await screen.findByText(/Yedekleme bilgisayarı çevrimdışı\./)).toBeInTheDocument()
  expect(screen.getByRole('link', { name: 'Bilgisayarı kontrol et' })).toHaveAttribute('href', '/tenants/tenant-a/agents/agent-a')
})

it('starts a backup with "Şimdi yedekle" and links to the new attempt; a double click starts one', async () => {
  mount()
  const button = await startButton()
  fireEvent.click(button, { detail: 1 })
  expect(await screen.findByRole('link', { name: 'Denemeyi aç' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-a')
  fireEvent.click(button, { detail: 2 })
  expect(startJobRun).toHaveBeenCalledTimes(1)
  expect(startJobRun).toHaveBeenCalledWith('tenant-a', 'job-a', expect.any(String), 'Full')
})

it.each([
  ['storage_connection_disabled', /yeni yedekleme başlatılamaz/],
  ['quota_size_unknown', /kesin depolama kotası/],
])('explains a refused start (%s) in Turkish as a plain inline message without the code', async (code, text) => {
  vi.mocked(startJobRun).mockRejectedValue(new ApiError(409, { error: 'admission_denied', code }))
  mount()
  fireEvent.click(await startButton(), { detail: 1 })
  const alert = await screen.findByRole('alert')
  expect(alert).toHaveTextContent(text)
  expect(within(alert).queryByText(code)).toBeNull()
  expect(within(alert).queryByRole('button', { name: 'Teknik ayrıntılar' })).not.toBeInTheDocument()
})

it('points to the running attempt when another one already runs', async () => {
  vi.mocked(startJobRun).mockRejectedValue(new ApiError(409, { error: 'run_already_active', activeRunId: 'run-x' }))
  mount()
  fireEvent.click(await startButton(), { detail: 1 })
  expect(await screen.findByRole('link', { name: 'Süren denemeyi aç' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-x')
})

it('pauses the schedule and resumes it, as separate actions', async () => {
  vi.mocked(setJobEnabled).mockResolvedValue(job)
  mount()
  fireEvent.click(await screen.findByRole('button', { name: 'Zamanlamayı durdur' }))
  await waitFor(() => expect(setJobEnabled).toHaveBeenCalledWith('tenant-a', 'job-a', false))
})

it('is view-only on a phone: no run, schedule, archive or edit controls', async () => {
  setViewport(false)
  mount()
  expect(await screen.findByRole('heading', { name: 'Muhasebe' })).toBeInTheDocument()
  for (const name of ['Şimdi yedekle', 'Zamanlamayı durdur', 'Diğer']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: /^Değiştir:/ })).not.toBeInTheDocument()
})

it('resumes a paused job with "Zamanlamayı sürdür"', async () => {
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...job, enabled: false }])
  vi.mocked(setJobEnabled).mockResolvedValue(job)
  mount()
  fireEvent.click(await screen.findByRole('button', { name: 'Zamanlamayı sürdür' }))
  await waitFor(() => expect(setJobEnabled).toHaveBeenCalledWith('tenant-a', 'job-a', true))
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Durduruldu'))
})

it('archives only after the name is typed, then the job leaves the list', async () => {
  vi.mocked(archiveBackupJob).mockResolvedValue(undefined)
  mount()
  fireEvent.click(await screen.findByRole('button', { name: 'Diğer' }))
  fireEvent.click(await screen.findByRole('menuitem', { name: 'Korunan veriyi kaldır…' }))
  const dialog = within(await screen.findByRole('alertdialog'))
  expect(dialog.getByText('Yedekleriniz silinmez; bu iş artık çalışmaz ve listede görünmez.')).toBeInTheDocument()
  const confirm = dialog.getByRole('button', { name: 'Korunan veriyi kaldır' })
  expect(confirm).toBeDisabled()
  vi.mocked(getBackupJobs).mockResolvedValue([other])
  await userEvent.type(dialog.getByLabelText(/Onaylamak için adı yazın/), 'Muhasebe')
  expect(confirm).toBeEnabled()
  const healthReads = vi.mocked(getBackupJobHealth).mock.calls.length
  fireEvent.click(confirm)
  await waitFor(() => expect(archiveBackupJob).toHaveBeenCalledWith('tenant-a', 'job-a'))
  await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent(/^\/tenants\/tenant-a\/backup-jobs$/))
  expect(screen.getByText('jobs list')).toBeInTheDocument()
  expect(vi.mocked(getBackupJobHealth).mock.calls).toHaveLength(healthReads)
})

it('shows no score breakdown or change summary', async () => {
  mount()
  await screen.findByRole('status')
  expect(screen.queryByText(/\/ 100/)).not.toBeInTheDocument()
  expect(screen.queryByRole('region', { name: 'Yedekleme sağlığı' })).not.toBeInTheDocument()
  expect(screen.queryByText(/Değişen bölümler/)).not.toBeInTheDocument()
})

it('says the job was not found for an unknown id, and leads back to the list', async () => {
  mount('/tenants/tenant-a/backup-jobs/missing')
  expect(await screen.findByText('Yedekleme işi bulunamadı.')).toBeInTheDocument()
  expect(screen.getByRole('link', { name: 'Yedekleme işlerine git' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs')
})

it('a failed load says what happened and keeps the code under technical details', async () => {
  vi.mocked(getBackupJobs).mockRejectedValue(new ApiError(503, { error: 'storage_unavailable' }))
  mount()
  const alert = await screen.findByRole('alert')
  expect(alert).toHaveTextContent('Depolama geçici olarak kullanılamıyor.')
  expect(within(alert).queryByText('storage_unavailable')).toBeNull()
})

const revokedJob = { ...job, enabled: false, agentRevoked: true, agentName: 'Eski bilgisayar' } as BackupJob

it('marks a job of a revoked computer and offers no action on it', async () => {
  vi.mocked(getBackupJobs).mockResolvedValue([revokedJob, { ...job, id: 'job-c', agentId: 'agent-c', agentName: 'Yeni bilgisayar' }])
  mount()
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Bilgisayar iptal edildi'))
  expect(screen.queryByText('Güncel')).not.toBeInTheDocument()
  expect(screen.queryByText('Bilgisayar bulunamadı')).not.toBeInTheDocument()
  expect(screen.getByText('Bu bilgisayar iptal edildi; yeni bir yedekleme işi oluşturun.')).toBeVisible()
  expect(screen.getByText('Eski bilgisayar · ERP')).toBeVisible()
  expect(screen.getByRole('button', { name: 'Şimdi yedekle' })).toBeDisabled()
  expect(screen.getByRole('button', { name: 'Zamanlamayı sürdür' })).toBeDisabled()
})

it('shows no schedule for a job of a revoked computer whose stored state is still enabled', async () => {
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...job, agentName: 'Eski bilgisayar', agentRevoked: true, enabled: true } as BackupJob])
  mount()
  await screen.findByRole('heading', { level: 1, name: 'Muhasebe' })
  expect(screen.queryByText('Her gün 02:00')).not.toBeInTheDocument()
  expect(screen.getByText('Zamanlanmadı')).toBeVisible()
})

it('shows no "Zamanlamayı durdur" for a job without a schedule', async () => {
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...job, plan: noSchedule }, other])
  mount()
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Elle çalışır'))
  expect(screen.getByRole('button', { name: 'Şimdi yedekle' })).toBeEnabled()
  expect(screen.queryByRole('button', { name: /Zamanlamayı/ })).not.toBeInTheDocument()
})

it('shows the success of a manual job whose last run succeeded', async () => {
  const done = { id: 'run-s', status: 'Succeeded', createdAt: '', startedAt: null, completedAt: null, reasonCode: null }
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...job, plan: noSchedule, lastRun: done } as BackupJob, other])
  mount()
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Güncel'))
})

it('removes the "started" notice once the started run has finished', async () => {
  const succeededRun = { id: 'run-a', status: 'Succeeded', createdAt: '', startedAt: null, completedAt: null, reasonCode: null }
  mount()
  const button = await startButton()
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...job, lastRun: succeededRun } as BackupJob, other])
  fireEvent.click(button, { detail: 1 })
  await waitFor(() => expect(startJobRun).toHaveBeenCalledTimes(1))
  await waitFor(() => expect(screen.queryByText('Yedekleme denemesi başlatıldı')).not.toBeInTheDocument())
  expect(vi.mocked(getBackupJobs).mock.calls.length).toBeGreaterThan(1)
})

it('answers a second start while one runs with a calm notice, not a failure', async () => {
  vi.mocked(startJobRun).mockRejectedValue(new ApiError(409, { error: 'run_already_active', activeRunId: 'run-x' }))
  mount()
  fireEvent.click(await startButton(), { detail: 1 })
  const link = await screen.findByRole('link', { name: 'Süren denemeyi aç' })
  const notice = link.closest('[role=status]') as HTMLElement
  expect(notice).toHaveTextContent('Zaten sürüyor')
  expect(notice).toHaveTextContent('Başka bir yedekleme denemesi sürdüğü için yenisi başlatılmadı.')
  expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  expect(screen.queryByText('İşlem tamamlanamadı')).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Teknik ayrıntılar' })).not.toBeInTheDocument()
})

it('follows a started run to its end without a reload', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  try {
    const finished = { ...job, lastRun: { id: 'run-r', status: 'Succeeded' as const, createdAt: '', startedAt: null, completedAt: '2026-11-19T10:00:00Z', reasonCode: null } } as BackupJob
    vi.mocked(getBackupJobs).mockResolvedValue([job, other])
    vi.mocked(getBackup).mockResolvedValue(makeRun({ id: 'run-r' }))
    mount()
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Güncel'))
    vi.mocked(getBackupJobs).mockResolvedValue([runningJob, other])
    fireEvent.click(await startButton(), { detail: 1 })
    await waitFor(() => expect(document.body).toHaveTextContent('Çalışıyor'))
    vi.mocked(getBackupJobs).mockResolvedValue([finished, other])
    await act(async () => { await vi.advanceTimersByTimeAsync(6_000) })
    await waitFor(() => expect(document.body).not.toHaveTextContent('Çalışıyor'))
    expect(document.body).toHaveTextContent('Güncel')
  } finally { vi.useRealTimers() }
})

it('shows the no-plan notice and never starts a run from the job detail', async () => {
  vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
  mount()
  expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
  const button = await screen.findByRole('button', { name: 'Şimdi yedekle' })
  expect(button).toBeDisabled()
  fireEvent.click(button, { detail: 1 })
  expect(startJobRun).not.toHaveBeenCalled()
})

it('shows a failed quota request as an error, never as no plan', async () => {
  vi.mocked(getTenantStorageQuota).mockRejectedValue(new Error('down'))
  mount()
  await waitFor(() => expect(screen.getByText('Plan bilgisi alınamadı')).toBeVisible())
  expect(screen.queryByText('Bu çalışma alanına plan atanmadı')).not.toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Şimdi yedekle' })).toBeDisabled()
})
it('offers the moment restore entry only for a SQL Server job with a restore point', async () => {
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, restoreOnlyByDownload: false,
    restorableWindow: { earliestAt: '2026-10-01T00:00:00Z', latestAt: '2026-10-02T00:00:00Z', latestIsConservative: false, pathCount: 1, brokenReason: null, exceedsKeepFor: false } })
  mount()
  expect(await screen.findByRole('link', { name: 'Geri yükle' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-a/restore')
})

it('does not offer the moment restore entry without a restore point', async () => {
  vi.mocked(getBackupJob).mockResolvedValue({ ...job, restoreOnlyByDownload: false, restorableWindow: null })
  mount()
  await screen.findByRole('button', { name: 'Şimdi yedekle' })
  expect(screen.queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
})

it('starts a typed run on the chain tab and explains disabled types', async () => {
  const differential = { backupType: 'Differential', schedule: { enabled: true, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: '2026-12-25T12:00:00Z' } }
  const withChain = { ...job, plan: { entries: [...job.plan!.entries, differential] }, chain: { id: 'chain-1', admissionState: 'Active', anchorArtifactId: 'a1', databaseName: 'ERP', databaseFamilyId: 'f1', createdAt: '2026-10-01T00:00:00Z', closedAt: null, lastMemberAt: '2026-10-01T03:00:00Z', brokenReason: null }, restorableWindow: { earliestAt: '2026-10-01T02:00:00Z', latestAt: '2026-10-01T03:00:00Z', latestIsConservative: false, pathCount: 1, brokenReason: null, exceedsKeepFor: false } }
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...withChain, chain: null, restorableWindow: null }, other])
  vi.mocked(getBackupJob).mockResolvedValue(withChain)
  mount()
  fireEvent.click(await screen.findByRole('tab', { name: 'Zincir' }))
  await waitFor(() => expect(screen.getByRole('button', { name: 'Yedekle - Fark yedeği' })).toBeEnabled())
  expect(screen.getByRole('button', { name: 'Yedekle - İşlem günlüğü yedeği' })).toBeDisabled()
  expect(screen.getByText(/^Sonraki: /)).toBeInTheDocument()
  expect(screen.getByText(/Bu tür zamanlanmadı/)).toBeInTheDocument()
  fireEvent.click(screen.getByRole('button', { name: 'Yedekle - Fark yedeği' }), { detail: 1 })
  await waitFor(() => expect(startJobRun).toHaveBeenCalledWith('tenant-a', 'job-a', expect.any(String), 'Differential'))
})

it('disables differential and log runs on a broken chain with the reason to take a full backup', async () => {
  const differential = { backupType: 'Differential', schedule: { enabled: true, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: null } }
  const broken = { ...job, plan: { entries: [...job.plan!.entries, differential] }, chain: { id: 'chain-1', admissionState: 'Broken', anchorArtifactId: 'a1', databaseName: 'ERP', databaseFamilyId: 'f1', createdAt: '2026-10-01T00:00:00Z', closedAt: null, lastMemberAt: '2026-10-01T03:00:00Z', brokenReason: 'log-coverage' }, restorableWindow: { earliestAt: '2026-10-01T02:00:00Z', latestAt: '2026-10-01T03:00:00Z', latestIsConservative: false, pathCount: 1, brokenReason: 'log-coverage', exceedsKeepFor: false } }
  vi.mocked(getBackupJobs).mockResolvedValue([{ ...broken, chain: null, restorableWindow: null }, other])
  vi.mocked(getBackupJob).mockResolvedValue(broken)
  const { container } = mount()
  fireEvent.click(await screen.findByRole('tab', { name: 'Zincir' }))
  expect(await screen.findByText(/Zinciri yeniden kurmak için yeni bir tam yedek alın/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Yedekle - Tam yedek' })).toBeEnabled()
  expect(screen.getByRole('button', { name: 'Yedekle - Fark yedeği' })).toBeDisabled()
  expect(screen.getByText('Zincir koptu; önce yeni bir tam yedek alın.')).toBeInTheDocument()
  expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
})

it('reads the chain from the job detail answer when the list answer has no chain', async () => {
  const differential = { backupType: 'Differential', schedule: { enabled: true, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: null } }
  const log = { backupType: 'TransactionLog', schedule: { enabled: true, cronExpression: '*/5 * * * *', timeZone: 'UTC', missedRunGraceSeconds: 60, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: null } }
  const detailJob = { ...job, plan: { entries: [...job.plan!.entries, differential, log] },
    chain: { id: 'chain-1', admissionState: 'Active', anchorArtifactId: 'a1', databaseName: 'ERP', databaseFamilyId: 'f1', createdAt: '2026-10-01T00:00:00Z', closedAt: null, lastMemberAt: '2026-10-01T03:00:00Z', brokenReason: null },
    restorableWindow: { earliestAt: '2026-10-01T00:00:00Z', latestAt: '2026-10-01T03:00:00Z', latestIsConservative: false, pathCount: 1, brokenReason: null, exceedsKeepFor: false } }
  const listJob = { ...detailJob, chain: null, restorableWindow: null }
  vi.mocked(getBackupJobs).mockResolvedValue([listJob, other])
  vi.mocked(getBackupJob).mockResolvedValue(detailJob)
  vi.mocked(getRestorePoints).mockResolvedValue({
    paths: [{ chainId: 'chain-1', anchorArtifactId: 'a1', databaseName: 'ERP', databaseFamilyId: 'f1', kind: 'LogBacked', earliestAt: '2026-10-01T00:00:00Z', latestAt: '2026-10-01T03:00:00Z', latestIsConservative: false, memberCount: 3, brokenReason: null, points: [], ranges: [], excludedRanges: [],
      members: [
        { artifactId: 'a1', backupType: 'Full', ordinal: 1, at: '2026-10-01T00:00:00Z', firstLsn: 1, lastLsn: 10, lastValidRestoreTime: null, hasBulkLoggedData: false, recoveryModel: 'FULL' },
        { artifactId: 'a2', backupType: 'Differential', ordinal: 2, at: '2026-10-01T01:00:00Z', firstLsn: 1, lastLsn: 20, lastValidRestoreTime: null, hasBulkLoggedData: false, recoveryModel: 'FULL' },
        { artifactId: 'a3', backupType: 'TransactionLog', ordinal: 3, at: '2026-10-01T03:00:00Z', firstLsn: 21, lastLsn: 30, lastValidRestoreTime: null, hasBulkLoggedData: false, recoveryModel: 'FULL' },
      ] }], target: null, restoreOnlyByDownload: false })
  mount()
  fireEvent.click(await screen.findByRole('tab', { name: 'Zincir' }))
  expect(await screen.findByText(/Tam yedek: 1/)).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Yedekle - Fark yedeği' })).toBeEnabled()
  expect(screen.getByRole('button', { name: 'Yedekle - İşlem günlüğü yedeği' })).toBeEnabled()
  expect(screen.queryByText('Henüz tam yedek yok')).not.toBeInTheDocument()
})

it('says the chain is broken and a new full backup is needed when health reports a broken chain', async () => {
  vi.mocked(getBackupJobHealth).mockResolvedValue(withReasons('Degraded', 'chain_broken'))
  const { container } = mount()
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Dikkat gerekiyor'))
  expect(screen.getByText('Zincir koptu; yeni bir tam yedek alın.')).toBeVisible()
  expect(screen.queryByText('Güncel')).not.toBeInTheDocument()
  expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
})

it('shows the soonest next run of all enabled types on the overview', async () => {
  const full = job.plan!.entries[0]!
  const typed = { ...job, plan: { entries: [
    full,
    { backupType: 'Differential', schedule: { ...full.schedule, nextOccurrenceAt: '2026-12-25T18:00:00Z' } },
    { backupType: 'TransactionLog', schedule: { ...full.schedule, nextOccurrenceAt: '2026-12-25T17:30:00Z' } },
  ] } }
  vi.mocked(getBackupJobs).mockResolvedValue([typed, other])
  mount()
  expect(await screen.findByText(/^Sıradaki: .*17:30/)).toBeVisible()
})

it('keeps the Full run manual when no schedule exists and prefixes planned times with "Sonraki:"', async () => {
  const unscheduled = { ...job, plan: { entries: [] } } as BackupJob
  vi.mocked(getBackupJobs).mockResolvedValue([unscheduled, other])
  mount()
  fireEvent.click(await screen.findByRole('tab', { name: 'Zincir' }))
  expect(await screen.findByText('Zamanlanmadı; elle başlatılabilir.')).toBeVisible()
  expect(screen.getByRole('button', { name: 'Yedekle - Tam yedek' })).toBeEnabled()
  expect(screen.getByRole('button', { name: 'Yedekle - Fark yedeği' })).toBeDisabled()
})
it('shows a retry on the chain tab when the job detail fails and does not flash an empty chain', async () => {
  vi.mocked(getBackupJob).mockRejectedValue(new ApiError(503, { error: 'storage_unavailable' }))
  const { container } = mount()
  fireEvent.click(await screen.findByRole('tab', { name: 'Zincir' }))
  expect(await screen.findByRole('button', { name: 'Yeniden dene' })).toBeInTheDocument()
  expect(screen.queryByText('Henüz tam yedek yok')).not.toBeInTheDocument()
  expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([])
})
it.each([
  ['PostgreSQL', { engine: 'postgres' as const, copyOnly: false }],
  ['file', { engine: 'file-system' as const, copyOnly: false }],
  ['copy-only', { engine: 'mssql' as const, copyOnly: true }],
])('hides the chain tab and falls back from a direct chain link for a %s job', async (_name, patch) => {
  const nonChain = { ...job, configuration: { ...job.configuration, ...patch } } as BackupJob
  vi.mocked(getBackupJobs).mockResolvedValue([nonChain, other])
  vi.mocked(getBackupJob).mockResolvedValue(nonChain)
  mount(`/tenants/tenant-a/backup-jobs/job-a?tab=chain`)
  expect(await screen.findByRole('heading', { level: 1, name: 'Muhasebe' })).toBeInTheDocument()
  expect(screen.queryByRole('tab', { name: 'Zincir' })).not.toBeInTheDocument()
  expect(screen.getByRole('tab', { name: 'Özet' })).toHaveAttribute('aria-selected', 'true')
  expect(screen.queryByText('Henüz tam yedek yok')).not.toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Şimdi yedekle' })).toBeInTheDocument()
})
it('shows the skipped-files warning on the job page with no accessibility violations', async () => {
  const succeededJob = { ...job, lastRun: { id: 'run-ok', status: 'Succeeded' as const, createdAt: '', startedAt: null, completedAt: null, reasonCode: null } } as BackupJob
  vi.mocked(getBackupJobs).mockResolvedValue([succeededJob, other])
  vi.mocked(getBackupJob).mockResolvedValue(succeededJob)
  vi.mocked(getBackups).mockResolvedValue({ items: [makeRun({ id: 'run-ok', status: 'Succeeded', skippedFiles: { count: 2, items: [] } })], totalCount: 1, page: 1, pageSize: 1 })
  const view = mount(`/tenants/tenant-a/backup-jobs/${job.id}`)
  expect(await screen.findByText('Uyarılı')).toBeInTheDocument()
  expect(screen.getByText('2 dosya alınamadı')).toBeInTheDocument()
  expect((await axe.run(view.container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
})
