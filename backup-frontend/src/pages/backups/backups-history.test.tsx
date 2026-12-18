import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { render as baseRender } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactElement } from 'react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { setViewport } from '@/test/viewport'
import { makeRun } from '@/features/backups/test-data'
import type { BackupRun, BackupRunFilters } from '@/features/backups/types'
import type { RestoreFilters, RestoreView } from '@/features/restores/types'
import { changeLanguage } from '@/lib/i18n/runtime'
import { fetchPagePrefix } from '@/features/backups/history'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota, noPlanQuota } from '@/features/storage/test-data'
import { BackupsPage } from './backups-page'

const render = (ui: ReactElement) => baseRender(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{ui}</QueryClientProvider>)

const state = vi.hoisted(() => ({
  runFilters: [] as BackupRunFilters[],
  restoreFilters: [] as RestoreFilters[],
  runs: [] as BackupRun[],
  restores: [] as RestoreView[],
}))
vi.mock('@tanstack/react-query', async importOriginal => ({ ...await importOriginal<typeof import('@tanstack/react-query')>(), useQueryClient: () => ({ refetchQueries: vi.fn() }) }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backups/api', () => ({ getBackups: async (_tenant: string, filters: BackupRunFilters) => { state.runFilters.push(filters); const page = filters.page ?? 1, size = filters.pageSize ?? 25; return { items: state.runs.slice((page - 1) * size, page * size), totalCount: state.runs.length, page, pageSize: size } } }))
vi.mock('@/features/restores/api', () => ({ getRestores: async (_tenant: string, filters: RestoreFilters) => { state.restoreFilters.push(filters); const page = filters.page ?? 1, size = filters.pageSize ?? 25; return { items: state.restores.slice((page - 1) * size, page * size), totalCount: state.restores.length, page, pageSize: size } } }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: [{ id: 'job-id', name: 'Günlük SQL yedeği' }], isPending: false, error: null }) }))
vi.mock('@/features/agents/hooks', () => ({ useAgents: () => ({ data: [{ agentId: 'agent-id', hostName: 'SQL ajanı' }], isPending: false, error: null }) }))
vi.mock('@/features/storage/api')
vi.mock('./backup-detail-page', () => ({ BackupDetailPage: () => <p>detail page</p> }))
vi.mock('@/pages/artifacts/artifact-detail-page', () => ({ ArtifactDetail: ({ id }: { id: string }) => <p>artifact block {id} destinations verification download share</p> }))
vi.mock('@/features/restores/source-backup', () => ({
  useSourceDatabaseName: () => ({ name: 'KaynakDB', createdAt: '2026-10-05T09:00:00Z' }),
  sourceBackupLabel: () => 'KaynakDB · 5 Ekim 2026',
}))

function makeRestore(patch: Partial<RestoreView> = {}): RestoreView {
  return {
    id: 'restore-1', artifactId: 'artifact-1', replicaId: 'replica-1', agentId: 'agent-id',
    status: 'Succeeded', mode: 'NewDatabase', overwritePolicy: 'Forbidden', sourceAccess: 'BackendRelayed',
    databaseName: 'UygulamaDB',
    target: { host: 'sql-host', port: 1433, integratedSecurity: true, databaseCredentialReference: null, encrypt: false, trustServerCertificate: false },
    options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true },
    createdAt: '2026-10-06T12:00:00Z', startedAt: '2026-10-06T12:01:00Z', completedAt: '2026-10-06T12:04:00Z',
    cancellationRequestedAt: null, failureCode: null, reason: null, targetState: null, targetStateSummary: null,
    progress: { stage: null, percent: null, at: null }, replicaPinned: false, result: null, attempts: [],
    ...patch,
  }
}

function succeededRun() {
  const run = makeRun({ id: 'run-new', status: 'Succeeded', createdAt: '2026-10-06T10:00:00Z', startedAt: '2026-10-06T10:01:00Z', completedAt: '2026-10-06T10:03:00Z' })
  run.attempts[0]!.artifacts = [{
    id: 'artifact-1', sizeBytes: 2_000_000_000, sourceChecksum: '', artifactChecksum: '', checksumAlgorithm: '',
    createdAt: '2026-10-06T10:02:00Z', backupType: 'Full', cancelDeleteAllowed: false, state: 'Available', acceptedAt: null,
    retentionExpiresAt: null, retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
    runId: run.id, jobId: run.jobId, attemptId: run.attempts[0]!.id,
    replicas: [{
      id: 'replica-1', storageProvider: 'local', storageTarget: '', key: '', sizeBytes: 2_000_000_000, checksum: '', checksumAlgorithm: '',
      verificationState: 'Verified', verificationMethod: '', createdAt: '2026-10-06T10:02:00Z', verifiedAt: null, status: 'Available', usable: true,
      deleteAttempts: 0, deletionExecutor: 'Backend', waitingForAgent: false,
    }],
    replication: { requiredVerifiedReplicas: 1, verifiedReplicas: 1, destinationCount: 1, status: 'Healthy', policySatisfied: true, destinations: [] },
  }]
  return run
}

beforeEach(() => {
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  setFeatureFlags({ sizeAnomaly: true })
  setViewport(true)
  state.runFilters = []
  state.restoreFilters = []
  state.runs = [
    succeededRun(),
    makeRun({ id: 'run-old', status: 'Failed', jobName: 'Haftalık iş', reasonCode: 'AgentLost', createdAt: '2026-10-05T08:00:00Z', startedAt: '2026-10-05T08:01:00Z', completedAt: '2026-10-05T08:02:00Z' }),
  ]
  state.restores = [makeRestore()]
})

afterEach(() => changeLanguage('tr'))

describe('backup history list', () => {
  it('shows one flat newest-first list with the absolute date and time in the row, relative time as tooltip', async () => {
    const { container } = render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await screen.findByRole('button', { name: 'UygulamaDB' })
    for (const name of ['Tarih', 'Başlık', 'Bilgisayar', 'Tür', 'Durum', 'Boyut', 'Süre']) {
      expect(screen.getAllByRole('columnheader', { name })).toHaveLength(1)
    }
    expect(screen.getAllByRole('table')).toHaveLength(1)
    expect(screen.queryByRole('heading', { name: /6 Ekim 2026/ })).not.toBeInTheDocument()
    const rows = screen.getAllByRole('row').filter((row) => !row.textContent?.startsWith('Tarih'))
    expect(rows[0]).toHaveTextContent('UygulamaDB')
    expect(rows[0]).toHaveTextContent('Geri yükleme')
    expect(rows[0]).toHaveTextContent('SQL ajanı')
    expect(rows[0]).toHaveTextContent('Başarılı')
    expect(rows[0]).toHaveTextContent('3 dk 0 sn')
    const time = rows[0]!.querySelector('time')
    expect(time?.textContent).toMatch(/\d{1,2} Eki 2026 \d{2}:\d{2}/)
    expect(time?.getAttribute('title')).toMatch(/önce|sonra|ay|s[au]at/i)
    expect(rows[1]!.querySelector('time')?.textContent).toMatch(/\d{1,2} Eki 2026 \d{2}:\d{2}/)
    expect(rows[1]).toHaveTextContent('Günlük SQL yedeği')
    expect(rows[1]).toHaveTextContent('Yedekleme')
    expect(rows[1]).toHaveTextContent('2 GB')
    expect(rows[1]).toHaveTextContent('2 dk 0 sn')
    expect(rows[2]).toHaveTextContent('Haftalık iş')
    expect(rows[2]).toHaveTextContent('Başarısız')
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })

  it('opens backup details in the shared sheet with facts, artifact block and restore action', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await userEvent.click(await screen.findByRole('button', { name: 'Günlük SQL yedeği' }))
    const dialog = await screen.findByRole('dialog', { name: /Günlük SQL yedeği/ })
    expect(within(dialog).getByText(/artifact block artifact-1/)).toBeInTheDocument()
    expect(dialog.className).toContain('w-[40rem]')
    expect(dialog.querySelector('[data-variant]')?.className).toContain('whitespace-nowrap')
    expect(within(dialog).getByText('SQL ajanı')).toBeInTheDocument()
    expect(within(dialog).getByRole('link', { name: 'Geri yükle' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new/restore')
    expect(within(dialog).getByRole('link', { name: /aç/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new')
  })

  it('keeps listing and restoring an existing backup when no plan is assigned', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
    await userEvent.click(await screen.findByRole('button', { name: 'Günlük SQL yedeği' }))
    const dialog = await screen.findByRole('dialog', { name: /Günlük SQL yedeği/ })
    expect(within(dialog).getByRole('link', { name: 'Geri yükle' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new/restore')
  })

  it('shows the failure reason in the sheet for a failed backup', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await userEvent.click(await screen.findByRole('button', { name: 'Haftalık iş' }))
    const dialog = await screen.findByRole('dialog', { name: /Haftalık iş/ })
    expect(dialog).toHaveTextContent(/bilgisayarı bağlantısı kaybedildi/)
    expect(within(dialog).queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
  })

  it('opens restore details in the sheet with target facts and a link to the restore detail', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await userEvent.click(await screen.findByRole('button', { name: 'UygulamaDB' }))
    const dialog = await screen.findByRole('dialog', { name: /UygulamaDB/ })
    expect(dialog).toHaveTextContent(/Yeni (Database|veritabanı)/)
    expect(within(dialog).getByText('SQL ajanı')).toBeInTheDocument()
    expect(within(dialog).getByRole('link', { name: /aç/ })).toHaveAttribute('href', '/tenants/tenant-a/restores/restore-1')
  })

  it('filters by kind from the URL', async () => {
    render(<MemoryRouter initialEntries={['/backup-runs?kind=restore']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'UygulamaDB' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Günlük SQL yedeği' })).not.toBeInTheDocument()
    expect(state.restoreFilters.at(-1)).toMatchObject({ purpose: 'All', agentId: undefined })
  })

  it('keeps restores at both inclusive edges of the Istanbul day range in the merged list', async () => {
    state.runs = []
    state.restores = [
      makeRestore({ id: 'edge-start', databaseName: 'Başlangıç DB', createdAt: '2026-10-05T21:00:00+00:00' }),
      makeRestore({ id: 'before-start', databaseName: 'Önceki gün DB', createdAt: '2026-10-05T20:59:59.999Z' }),
      makeRestore({ id: 'edge-end', databaseName: 'Bitiş DB', createdAt: '2026-10-06T23:59:59.999+03:00' }),
      makeRestore({ id: 'next-day', databaseName: 'Sonraki gün DB', createdAt: '2026-10-06T21:00:00Z' }),
    ]
    render(<MemoryRouter initialEntries={['/backup-runs?from=2026-10-06&to=2026-10-06']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Başlangıç DB' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Bitiş DB' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Önceki gün DB' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Sonraki gün DB' })).not.toBeInTheDocument()
  })

  it('does not send a backup-only status to the restores query and hides restore entries for it', async () => {
    render(<MemoryRouter initialEntries={['/backup-runs?status=Paused']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Günlük SQL yedeği' })).toBeInTheDocument()
    expect(state.restoreFilters.at(-1)?.status).toBeUndefined()
    expect(state.restoreFilters).toHaveLength(0)
    expect(screen.queryByRole('button', { name: 'UygulamaDB' })).not.toBeInTheDocument()
  })

  it('shows the list in English', async () => {
    changeLanguage('en')
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'UygulamaDB' })).toBeInTheDocument()
    const rows = screen.getAllByRole('row').slice(1)
    expect(rows[0]).toHaveTextContent('Restore')
    expect(rows[1]).toHaveTextContent('Backup')
    expect(screen.getAllByRole('columnheader', { name: 'Date' })).toHaveLength(1)
    expect(screen.getAllByRole('columnheader', { name: 'Status' })).toHaveLength(1)
  })

  it('on a phone shows entries as cards and the sheet without the restore action', async () => {
    setViewport(false)
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(await screen.findAllByRole('listitem')).toHaveLength(3)
    await userEvent.click(screen.getByRole('button', { name: 'Günlük SQL yedeği' }))
    const dialog = await screen.findByRole('dialog', { name: /Günlük SQL yedeği/ })
    expect(within(dialog).queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
  })

  it('pages the merged list correctly: page 2 of the interleaved runs and restores, fetching the prefix from page 1 of both endpoints', async () => {
    state.runs = Array.from({ length: 12 }, (_, i) => makeRun({ id: `run-${i}`, status: 'Succeeded', jobName: `İş ${i}`, createdAt: `2026-10-06T${String(22 - i * 2).padStart(2, '0')}:00:00Z`, startedAt: `2026-10-06T${String(22 - i * 2).padStart(2, '0')}:01:00Z`, completedAt: `2026-10-06T${String(22 - i * 2).padStart(2, '0')}:03:00Z` }))
    state.restores = Array.from({ length: 12 }, (_, i) => makeRestore({ id: `restore-${i}`, databaseName: `DB ${i}`, createdAt: `2026-10-06T${String(21 - i * 2).padStart(2, '0')}:00:00Z`, startedAt: `2026-10-06T${String(21 - i * 2).padStart(2, '0')}:01:00Z`, completedAt: `2026-10-06T${String(21 - i * 2).padStart(2, '0')}:03:00Z` }))
    render(<MemoryRouter initialEntries={['/backup-runs?page=2&pageSize=10']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'DB 5' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'İş 0' })).not.toBeInTheDocument()
    expect(state.runFilters.at(-1)).toMatchObject({ page: 1, pageSize: 20 })
    expect(state.restoreFilters.at(-1)).toMatchObject({ page: 1, pageSize: 20 })
  })

  it('sorts the merged list exactly by job name on page 2 beyond the date-ordered prefix', async () => {
    state.runs = Array.from({ length: 4 }, (_, i) => makeRun({ id: `run-${i}`, status: 'Succeeded', jobName: `Zulu işi ${i}`, createdAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:00:00Z`, startedAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:01:00Z`, completedAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:03:00Z` }))
    const names = [...Array.from({ length: 22 }, (_, i) => `Restore ${String(i + 1).padStart(2, '0')}`), 'Golf DB', 'Alpha DB']
    state.restores = names.map((databaseName, i) => makeRestore({ id: `restore-${i}`, databaseName, createdAt: new Date(Date.UTC(2026, 9, 6, 23 - i)).toISOString(), startedAt: `2026-10-06T${String(21 - i).padStart(2, '0')}:01:00Z`, completedAt: `2026-10-06T${String(21 - i).padStart(2, '0')}:03:00Z` }))
    render(<MemoryRouter initialEntries={['/backup-runs?page=2&pageSize=10&sort=jobName&dir=asc']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Restore 09' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Restore 18' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Alpha DB' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Restore 19' })).not.toBeInTheDocument()
  })

  it('sorts the merged list exactly by status on page 2 beyond the date-ordered prefix', async () => {
    state.runs = Array.from({ length: 4 }, (_, i) => makeRun({ id: `run-${i}`, status: 'Succeeded', jobName: `Çalışma ${i + 1}`, createdAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:00:00Z`, startedAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:01:00Z`, completedAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:03:00Z` }))
    state.restores = [...Array.from({ length: 23 }, (_, i) => makeRestore({ id: `restore-${i}`, databaseName: `Geri DB ${i}`, createdAt: new Date(Date.UTC(2026, 9, 6, 23 - i)).toISOString() })), makeRestore({ id: 'restore-failed', databaseName: 'Hata DB', status: 'Failed', createdAt: '2026-10-05T00:00:00Z' })]
    render(<MemoryRouter initialEntries={['/backup-runs?page=2&pageSize=10&sort=status&dir=asc']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Geri DB 5' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Geri DB 14' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Hata DB' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Çalışma 1' })).not.toBeInTheDocument()
  })

  it('sorts the merged list exactly by size descending on page 2 beyond the date-ordered prefix', async () => {
    state.runs = Array.from({ length: 24 }, (_, i) => { const run = succeededRun(); run.id = `run-${i}`; run.jobName = `Boyut işi ${i}`; run.attempts[0]!.artifacts[0]!.sizeBytes = (i + 1) * 10 * 1_000_000; return run })
    state.restores = [makeRestore({ id: 'restore-1' }), makeRestore({ id: 'restore-2', databaseName: 'İkinci DB' })]
    render(<MemoryRouter initialEntries={['/backup-runs?page=2&pageSize=10&sort=size&dir=desc']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Boyut işi 13' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Boyut işi 4' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Boyut işi 23' })).not.toBeInTheDocument()
  })

  it('sorts the merged list exactly by duration on page 2 beyond the date-ordered prefix', async () => {
    state.runs = Array.from({ length: 2 }, (_, i) => makeRun({ id: `run-${i}`, status: 'Succeeded', jobName: `Uzun iş ${i}`, createdAt: `2026-10-06T${String(22 - i).padStart(2, '0')}:00:00Z`, startedAt: '2026-10-06T00:00:00Z', completedAt: '2026-10-06T08:20:00Z' }))
    const minutes = [...Array.from({ length: 20 }, (_, i) => 240 - i * 10), 40, 30, 20, 10]
    state.restores = minutes.map((minute, i) => makeRestore({ id: `restore-${i}`, databaseName: `Süre ${minute} DB`, createdAt: new Date(Date.UTC(2026, 9, 6, 23 - i)).toISOString(), startedAt: '2026-10-06T06:00:00Z', completedAt: new Date(Date.UTC(2026, 9, 6, 6, 0) + minute * 60000).toISOString() }))
    render(<MemoryRouter initialEntries={['/backup-runs?page=2&pageSize=10&sort=duration&dir=asc']}><BackupsPage /></MemoryRouter>)
    expect(await screen.findByRole('button', { name: 'Süre 110 DB' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Süre 200 DB' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Süre 10 DB' })).not.toBeInTheDocument()
  })

})

describe('fetchPagePrefix', () => {
  it('fetches in chunks of at most 100 until the prefix is covered, and stops at the total', async () => {
    const calls: [number, number][] = []
    const fetchPage = async (page: number, pageSize: number) => { calls.push([page, pageSize]); expect(pageSize).toBeLessThanOrEqual(100); const items = Array.from({ length: Math.max(0, Math.min(pageSize, 250 - (page - 1) * pageSize)) }, (_, i) => (page - 1) * pageSize + i); return { items, totalCount: 250 } }
    const result = await fetchPagePrefix(fetchPage, 125)
    expect(result.items).toHaveLength(200)
    expect(result.totalCount).toBe(250)
    expect(calls).toEqual([[1, 100], [2, 100]])
    const small = await fetchPagePrefix(fetchPage, 500)
    expect(small.items).toHaveLength(250)
  })
})
