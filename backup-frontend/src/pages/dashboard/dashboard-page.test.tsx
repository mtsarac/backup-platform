import { act, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { setViewport } from '@/test/viewport'
import axe from 'axe-core'
import { changeLanguage } from '@/lib/i18n/runtime'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { getAgents } from '@/features/agents/api'
import { getBackupJobs, getHealthTimeline, startJobRun } from '@/features/backup-jobs/api'
import type { BackupJobHealth } from '@/features/backup-jobs/health'
import { healthyJobHealth } from '@/features/backup-jobs/test-fixtures'
import type { BackupJob } from '@/features/backup-jobs/types'
import { getBackup, getBackups } from '@/features/backups/api'
import { makeRun } from '@/features/backups/test-data'
import type { BackupRun } from '@/features/backups/types'
import { getDashboard, getHealthSummary } from '@/features/dashboard/api'
import { getRestores } from '@/features/restores/api'
import { getTenantStorageQuota } from '@/features/storage/api'
import type { Agent } from '@/features/agents/types'
import type { TenantQuota } from '@/features/storage/types'
import { DashboardPage } from './dashboard-page'
import { assignedPlan } from '@/features/storage/test-data'
import { makeDashboard, makeHealthSummary } from '@/features/dashboard/test-data'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { name: 'Tenant A' } }) }))
vi.mock('@/features/agents/api')
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/backups/api')
vi.mock('@/features/dashboard/api')
vi.mock('@/features/restores/api')
vi.mock('@/features/storage/api')

const schedule = { enabled: true, cronExpression: '0 2 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z' } as const
const plan = { entries: [{ backupType: 'Full', schedule }] } as const
const makeJob = (id: string, name: string, patch: Partial<BackupJob> = {}) => ({ id, name, agentId: 'agent-a', agentName: 'Ofis', enabled: true, configuration: { engine: 'mssql', database: `${name}-db` }, plan, lastRun: null, ...patch }) as unknown as BackupJob
const health = (jobId: string, reason: string | null, patch: Partial<BackupJobHealth> = {}, factor: keyof BackupJobHealth['factors'] = 'freshness'): BackupJobHealth => {
  const base = { ...healthyJobHealth, jobId, jobName: jobId }
  if (!reason) return { ...base, ...patch }
  return { ...base, state: 'Critical', score: 30, ...patch, factors: { ...base.factors, [factor]: { ...base.factors[factor]!, score: 0, reason } } }
}
const agent = (connectivity: Agent['connectivity'], agentId = 'agent-a') => ({ agentId, connectivity, hostName: agentId }) as Agent
const day = (index: number, status: string, attemptCount = status === 'Succeeded' ? 1 : 0) => ({ date: `2026-11-${String(index + 1).padStart(2, '0')}`, status, attemptCount })
const strip = (...overrides: [number, string, number?][]) => Array.from({ length: 14 }, (_, index) => { const hit = overrides.find(([at]) => at === index); return hit ? day(index, hit[1]!, hit[2]!) : day(index, 'NoBackup') })
const succeeded = strip([13, 'Succeeded'])
const quota = (patch: Partial<TenantQuota> = {}) => ({ limitBytes: null, unlimited: true, usedBytes: 0, reservedBytes: 0, remainingBytes: null, state: 'Unlimited', plan: assignedPlan, ...patch }) as TenantQuota
const page = (items: BackupRun[], totalCount = items.length) => ({ items, totalCount, page: 1, pageSize: 5 })

let jobs: BackupJob[]
let healths: BackupJobHealth[]
let days: Record<string, ReturnType<typeof strip>>
let noSuccess: Set<string>

function mount() {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return { ...render(<QueryClientProvider client={cache}><MemoryRouter><DashboardPage /></MemoryRouter></QueryClientProvider>), cache }
}
const row = async (name: string) => {
  const table = await screen.findByRole('table', { name: 'Yedekleme işleri' })
  return within(table).getByRole('link', { name }).closest('tr')!
}
const menu = async (name: string) => {
  const item = await row(name)
  await userEvent.click(within(item).getByRole('button', { name: `İşlemler - ${name}` }))
}

beforeEach(() => {
  vi.clearAllMocks()
  jobs = [makeJob('job-a', 'Muhasebe')]
  healths = [health('job-a', null)]
  days = { 'job-a': succeeded }
  noSuccess = new Set()
  vi.mocked(getBackupJobs).mockImplementation(async () => jobs)
  vi.mocked(getAgents).mockResolvedValue([agent('online')])
  vi.mocked(getHealthSummary).mockImplementation(async () => (makeHealthSummary({ totalJobs: jobs.length, state: null, jobs: healths })))
  vi.mocked(getHealthTimeline).mockImplementation(async () => ({ timeZone: 'UTC', jobs: jobs.map(job => ({ jobId: job.id, jobName: job.name, days: days[job.id]! ?? strip() })) }))
  vi.mocked(getDashboard).mockResolvedValue(makeDashboard({ artifacts: { total: 1, sizeBytes: 5_000_000_000, deletePending: 0, deleteFailed: 0 }, recentRuns: [], upcomingJobs: [] }))
  vi.mocked(getBackups).mockImplementation(async (_tenant, filters) => {
    if (!filters?.jobId) return page([makeRun({ id: 'run-last', jobName: 'Muhasebe', status: 'Succeeded', completedAt: '2026-11-18T02:00:00Z' })], 1)
    if (noSuccess.has(filters.jobId)) return page([], 0)
    return page([makeRun({ id: `run-${filters.jobId}-${filters.pageSize ?? 25}`, jobName: filters.jobId, status: 'Succeeded' })], 1)
  })
  vi.mocked(getBackup).mockResolvedValue(makeRun({ id: 'run-r' }))
  vi.mocked(getRestores).mockResolvedValue({ items: [], totalCount: 0, page: 1, pageSize: 1 })
  vi.mocked(getTenantStorageQuota).mockResolvedValue(quota())
  vi.mocked(startJobRun).mockResolvedValue(makeRun({ id: 'run-new' }))
})
afterEach(() => vi.useRealTimers())

describe('jobs table', () => {
  it('lists every job in one table with its computer and connection state', async () => {
    jobs = [makeJob('job-a', 'Muhasebe'), makeJob('job-b', 'Satış', { agentId: 'agent-b', agentName: 'Depo' })]
    healths = [health('job-a', null), health('job-b', null)]
    vi.mocked(getAgents).mockResolvedValue([agent('online'), agent('unknown', 'agent-b')])
    mount()
    const table = await screen.findByRole('table', { name: 'Yedekleme işleri' })
    expect(within(table).getByText('Muhasebe')).toBeVisible()
    expect(within(table).getByText('Satış')).toBeVisible()
    const expand = within(table).getByRole('button', { name: 'Muhasebe ayrıntısını aç' })
    expect(expand.className).toContain('min-h-control')
    expect(expand.className).not.toMatch(/(?:^|\s)(?:size-6|min-h-0|min-w-0)!?(?:\s|$)/)
    await userEvent.click(expand)
    expect(within(table).getByText('Ofis')).toBeVisible()
    expect(within(table).getByText('Çevrimiçi')).toBeVisible()
    await userEvent.click(within(table).getByRole('button', { name: 'Satış ayrıntısını aç' }))
    expect(within(table).getByText('Depo')).toBeVisible()
    expect(within(table).getByText('Bağlantı bilinmiyor')).toBeVisible()
  })

  it.each([
    ['healthy', {}, 'Güncel'],
    ['the backend says Critical', { health: health('job-a', 'backup_stale') }, 'Dikkat gerekiyor'],
    ['no success yet', { health: health('job-a', 'backup_missing'), succeeded: false }, 'İlk yedek bekleniyor'],
    ['manual', { job: { plan: { entries: [{ ...plan.entries[0], schedule: { ...schedule, enabled: false } }] } } as Partial<BackupJob>, health: health('job-a', 'schedule_unavailable') }, 'Elle çalışır'],
    ['running', { job: { lastRun: { id: 'run-r', status: 'Running' as const, createdAt: '', startedAt: null, completedAt: null, reasonCode: null } } }, 'Çalışıyor %35'],
  ])('says one word for the row: %s', async (_name, setup: { health?: BackupJobHealth; job?: Partial<BackupJob>; succeeded?: boolean }, word) => {
    jobs = [makeJob('job-a', 'Muhasebe', setup.job)]
    if (setup.health) healths = [setup.health]
    if (setup.succeeded === false) noSuccess.add('job-a')
    mount()
    expect(await within(await row('Muhasebe')).findByText(word)).toBeVisible()
  })

  it('searches the table and clears the filter', async () => {
    jobs = [makeJob('job-a', 'Muhasebe'), makeJob('job-b', 'Satış', { agentId: 'agent-b', agentName: 'Depo' })]
    healths = [health('job-a', null), health('job-b', null)]
    mount()
    await screen.findByRole('table', { name: 'Yedekleme işleri' })
    await userEvent.type(screen.getByRole('searchbox', { name: 'İşlerde ara' }), 'SATIS{Enter}')
    const filtered = await screen.findByRole('table', { name: 'Yedekleme işleri' })
    expect(within(filtered).queryByText('Muhasebe')).not.toBeInTheDocument()
    expect(within(filtered).getByText('Satış')).toBeVisible()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(within(screen.getByRole('table', { name: 'Yedekleme işleri' })).getByText('Muhasebe')).toBeVisible())
  })
})

describe('health line and KPI cards', () => {
  it('shows one compact health line and no repeated attention KPI', async () => {
    healths = [health('job-a', 'backup_stale')]
    mount()
    const header = (await screen.findByRole('heading', { level: 1, name: 'Ana sayfa' })).closest('header')!
    await waitFor(() => expect(within(header).getByText('Dikkat gerekiyor')).toBeVisible())
    expect(within(header).getByText('1 iş · 1 bilgisayar')).toBeVisible()
    expect(screen.queryByRole('link', { name: /Dikkat gerekiyor/ })).not.toBeInTheDocument()
  })

  it('stretches the KPI cards to equal height and gives each one a hint', async () => {
    mount()
    await row('Muhasebe')
    const grid = screen.getByText('Korunan bilgisayar').closest('.grid') as HTMLElement
    expect(grid).not.toHaveClass('items-start')
    expect(within(grid).getByText('Tümü çevrimiçi')).toBeVisible()
    expect(within(grid).getByText('0 dikkat gerektiriyor')).toBeVisible()
    expect(within(grid).getByText('0 başarısız')).toBeVisible()
  })

  it('offers exactly one primary action', async () => {
    healths = [health('job-a', 'backup_stale')]
    const view = mount()
    await row('Muhasebe')
    const primary = [...view.container.querySelectorAll('a[class*="bg-primary"], button[class*="bg-primary"]')]
    expect(primary).toHaveLength(1)
    expect(primary[0]).toHaveAccessibleName('Yeni yedekleme işi')
  })
})

describe('row expansion', () => {
  it('loads recent runs from the per-job endpoint, including a job missing from recentRuns', async () => {
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Muhasebe ayrıntısını aç' }))
    expect(await screen.findByRole('list', { name: 'Muhasebe son yedeklemeleri' })).toBeVisible()
    expect(getBackups).toHaveBeenCalledWith('tenant-a', { jobId: 'job-a', page: 1, pageSize: 5 }, expect.anything())
  })

  it('never shows another job runs when switching rows', async () => {
    jobs = [makeJob('job-a', 'Muhasebe'), makeJob('job-b', 'Satış')]
    healths = [health('job-a', null), health('job-b', null)]
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Muhasebe ayrıntısını aç' }))
    const first = await screen.findByRole('list', { name: 'Muhasebe son yedeklemeleri' })
    expect(within(first).getByRole('link')).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-job-a-5')
    await userEvent.click(screen.getByRole('button', { name: 'Satış ayrıntısını aç' }))
    const second = await screen.findByRole('list', { name: 'Satış son yedeklemeleri' })
    expect(within(second).getByRole('link')).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-job-b-5')
    expect(screen.queryByRole('list', { name: 'Muhasebe son yedeklemeleri' })).not.toBeInTheDocument()
  })

  it('keeps the other rows usable when one expansion fails', async () => {
    jobs = [makeJob('job-a', 'Muhasebe'), makeJob('job-b', 'Satış')]
    healths = [health('job-a', null), health('job-b', null)]
    vi.mocked(getBackups).mockImplementation(async (_tenant, filters) => {
      if (filters?.jobId === 'job-a' && filters.pageSize === 5) throw new Error('down')
      if (filters?.jobId === 'job-b') return page([makeRun({ id: 'run-b' })], 1)
      return page([], 0)
    })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Muhasebe ayrıntısını aç' }))
    expect(await screen.findByText('Muhasebe yedeklemeleri alınamadı')).toBeVisible()
    await userEvent.click(screen.getByRole('button', { name: 'Satış ayrıntısını aç' }))
    expect(await screen.findByRole('list', { name: 'Satış son yedeklemeleri' })).toBeVisible()
    expect(screen.queryByText('Muhasebe yedeklemeleri alınamadı')).not.toBeInTheDocument()
  })
})

describe('row menu', () => {
  it('disables restore with a reason when the job has no successful backup', async () => {
    noSuccess.add('job-a')
    mount()
    await menu('Muhasebe')
    const restore = await screen.findByRole('menuitem', { name: /Geri yükle/ })
    expect(restore).toHaveTextContent('henüz yedek yok')
    expect(restore.querySelector('a')).toBeNull()
    expect(screen.getByRole('menuitem', { name: 'Ayrıntıyı gör' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-a')
  })

  it('links restore to the newest successful run', async () => {
    mount()
    await menu('Muhasebe')
    expect(await screen.findByRole('menuitem', { name: 'Geri yükle - Muhasebe' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-job-a-1/restore')
  })
})

describe('load states', () => {
  it('shows a retryable error when the dashboard load fails', async () => {
    vi.mocked(getBackupJobs).mockRejectedValue(new Error('down'))
    mount()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Veriler alınamadı')
    expect(within(alert).getByRole('button')).toBeVisible()
  })

  it('shows the start steps, the empty table state and storage, without a next backup', async () => {
    jobs = []
    healths = []
    mount()
    expect(await screen.findByText('Başlangıç adımları')).toBeVisible()
    expect(screen.getByText('Korunan verileriniz burada görünecek.')).toBeVisible()
    expect(screen.getByRole('heading', { name: 'Depolama' })).toBeVisible()
    expect(screen.getByText('Henüz yedekleme yok')).toBeVisible()
    expect(screen.queryByRole('heading', { name: 'Sıradaki ve son yedek' })).not.toBeInTheDocument()
  })
})

describe('attention band', () => {
  it('starts a backup from the band', async () => {
    healths = [health('job-a', 'backup_stale')]
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Şimdi yedekle' }))
    await waitFor(() => expect(startJobRun).toHaveBeenCalledWith('tenant-a', 'job-a', expect.any(String), undefined))
    expect(await screen.findByRole('link', { name: 'Denemeyi aç' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new')
  })

  it('says the chain is broken and a new full backup is needed', async () => {
    healths = [health('job-a', 'chain_broken')]
    mount()
    expect(await screen.findByRole('region', { name: 'Dikkat gerekiyor' })).toHaveTextContent('Muhasebe: yedekleme zinciri koptu; yeni bir tam yedek alın')
    expect(screen.queryByText('Güncel')).not.toBeInTheDocument()
  })

  it('shows a neutral running band while nothing needs attention', async () => {
    jobs = [makeJob('job-a', 'Muhasebe', { lastRun: { id: 'run-r', status: 'Running' as const, createdAt: '', startedAt: null, completedAt: null, reasonCode: null } })]
    mount()
    expect(await screen.findByRole('region', { name: 'Çalışan yedekleme' })).toHaveTextContent('Muhasebe: yedekleme çalışıyor %35')
  })
})

describe('cards', () => {
  it('shows the nearest next backup and the latest successful backup', async () => {
    vi.mocked(getDashboard).mockResolvedValue(makeDashboard({ artifacts: { total: 1, sizeBytes: 5_000_000_000, deletePending: 0, deleteFailed: 0 }, recentRuns: [], upcomingJobs: [
      makeJob('job-b', 'Geç', { nextOccurrenceAt: '2026-11-21T02:00:00Z' }),
      makeJob('job-c', 'Erken', { nextOccurrenceAt: '2026-11-20T02:00:00Z' }),
    ] }))
    mount()
    const card = (await screen.findByRole('heading', { name: 'Sıradaki ve son yedek' })).closest('section')!
    expect(within(card).getByRole('link', { name: 'Erken' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-c')
    expect(within(card).queryByRole('link', { name: 'Geç' })).not.toBeInTheDocument()
    expect(within(card).getByRole('link', { name: 'Muhasebe' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-last')
  })

  it('draws the quota meter with reserved space when the plan has a limit', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(quota({ limitBytes: 10_000_000_000, unlimited: false, usedBytes: 5_000_000_000, reservedBytes: 2_000_000_000, state: 'Warning' }))
    mount()
    const card = (await screen.findByRole('heading', { name: 'Depolama' })).closest('section')!
    const meter = await within(card).findByRole('progressbar', { name: 'Kota kullanımı' })
    expect(meter).toHaveAttribute('aria-valuenow', '70')
    expect(meter).toHaveAttribute('aria-valuetext', '7 GB / 10 GB ayrılmış (%70)')
    expect(within(card).getByText('5 GB / 10 GB')).toBeVisible()
    expect(within(card).getByText('Plan: Standart')).toBeVisible()
    expect(within(card).getByRole('link', { name: 'Yönet' })).toHaveAttribute('href', '/tenants/tenant-a/storage')
  })
})

describe('jobs of a revoked computer', () => {
  const revoked = (id: string, name: string) => makeJob(id, name, { agentId: 'agent-r', agentName: 'Eski bilgisayar', enabled: false, agentRevoked: true })

  it('lists them in their own quiet group below the live jobs', async () => {
    jobs = [makeJob('job-a', 'Muhasebe'), revoked('job-r', 'Eski iş')]
    healths = [health('job-a', null), health('job-r', 'backup_stale')]
    mount()
    await row('Muhasebe')
    expect(screen.queryByRole('region', { name: 'Eski bilgisayar' })).not.toBeInTheDocument()
    const group = screen.getByRole('region', { name: 'Bilgisayarı iptal edilmiş işler' })
    expect(within(group).getByRole('link', { name: 'Eski iş' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-r')
    expect(within(group).getByText('Bilgisayar iptal edildi')).toBeVisible()
    const regions = screen.getAllByRole('region')
    expect(regions.indexOf(group)).toBeGreaterThan(regions.indexOf(screen.getByRole('region', { name: 'Korunan veriler' })))
  })
})

describe('plan access', () => {
  it('shows the no-plan notice and never starts a run from the band', async () => {
    healths = [health('job-a', 'backup_stale')]
    vi.mocked(getTenantStorageQuota).mockResolvedValue(quota({ plan: null }))
    mount()
    expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
    const button = await screen.findByRole('button', { name: 'Şimdi yedekle' })
    expect(button).toBeDisabled()
    await userEvent.click(button)
    expect(startJobRun).not.toHaveBeenCalled()
  })
})

describe('mobile', () => {
  it('keeps the layout view-only', async () => {
    setViewport(false)
    mount()
    const list = await screen.findByRole('list', { name: 'Yedekleme işleri' })
    expect(within(list).getByText('Güncel')).toBeVisible()
    expect(within(list).queryByRole('button')).not.toBeInTheDocument()
    expect(within(list).queryByRole('link', { name: /Geri yükle/ })).not.toBeInTheDocument()
  })
})

it('asks for fresh data every 15 seconds', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  mount()
  await row('Muhasebe')
  const before = vi.mocked(getBackupJobs).mock.calls.length
  await act(() => vi.advanceTimersByTimeAsync(15_100))
  expect(vi.mocked(getBackupJobs).mock.calls.length).toBeGreaterThan(before)
  expect(vi.mocked(getHealthTimeline).mock.calls.length).toBeGreaterThan(1)
  expect(vi.mocked(getDashboard).mock.calls.length).toBeGreaterThan(1)
})

it.each(['tr', 'en'] as const)('has no axe violations in %s', async language => {
  healths = [health('job-a', 'backup_stale')]
  changeLanguage(language)
  const view = mount()
  await screen.findByRole('table')
  const result = await axe.run(view.container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
  changeLanguage('tr')
  expect(result.violations.map(v => v.id)).toEqual([])
})
it('shows the skipped-files warning on a successful latest run with no accessibility violations', async () => {
  const skippedFiles = { count: 2, items: [{ path: 'a.txt', reason: 'AccessDenied' }] }
  jobs[0] = makeJob('job-a', 'Muhasebe', { lastRun: makeRun({ id: 'run-ok', status: 'Succeeded' }) as unknown as BackupJob['lastRun'] })
  vi.mocked(getBackups).mockImplementation(async () => page([makeRun({ id: 'run-ok', status: 'Succeeded', skippedFiles })], 1))
  const view = mount()
  const table = await screen.findByRole('table', { name: 'Yedekleme işleri' })
  expect(within(table).getByText('Uyarılı')).toBeInTheDocument()
  expect(within(table).getByText('2 dosya alınamadı')).toBeInTheDocument()
  expect((await axe.run(view.container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
})
