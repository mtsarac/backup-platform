import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { execFileSync } from 'node:child_process'
import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import axe from 'axe-core'
import type { RestoreView } from './types'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { ApiError } from '@/lib/api/client'
import type { BackupJob } from '@/features/backup-jobs/types'
import { ChainRestoreWizard } from './chain-restore-wizard'
import * as ChainApi from './api'
import type { RestorePlanPrecheckView, RestorePointResolution, RestoreTargetsResponse } from './types'

const tenancy = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => tenancy }))
vi.mock('./api', async (importOriginal) => ({ ...await importOriginal<typeof ChainApi>(), getRestorePoints: vi.fn(), precheckChainRestore: vi.fn(), startChainRestore: vi.fn(), startRestorePrecheck: vi.fn(), getRestoreTargets: vi.fn(), getRestore: vi.fn(), getRestores: vi.fn(), startRestoreDiscovery: vi.fn() }))
import { formatInstant, resolveLocalTime, wallClock } from './chain-moment'
import { formatDay } from '@/lib/format'

const job: BackupJob = {
  id: 'job-1', createdAt: '2026-10-01T08:00:00Z', name: 'ERP backup', agentId: 'agent-a', agentName: 'SQL Agent',
  enabled: true, overlapPolicy: 'Skip', plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cron: '0 2 * * *', timeZone: 'Europe/Istanbul', graceMinutes: 30 } }] },
  nextOccurrenceAt: null, lastRun: null, restoreOnlyByDownload: false, agentRevoked: false,
  configuration: { engine: 'mssql', host: 'sql.local', port: 1433, database: 'SalesDB', integratedSecurity: true, destinations: [], checksumPolicy: 'Preferred', compressionPolicy: 'Preferred', encryptionPolicy: 'Disabled' },
} as unknown as BackupJob

const paths: RestorePointResolution['paths'] = [{
  chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1',
  kind: 'LogBacked', earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T14:35:00Z',
  latestIsConservative: false, memberCount: 3, brokenReason: null, members: [],
  points: [], excludedRanges: [], ranges: [{ earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T14:35:00Z' }],
}]
const anchorMember = { artifactId: 'anchor-1', backupType: 'Full', ordinal: 1, at: '2026-11-10T06:00:00Z', firstLsn: 100, lastLsn: 120, lastValidRestoreTime: null, hasBulkLoggedData: false, recoveryModel: 'Full' }

const latestResolution: RestorePointResolution = {
  paths, target: { outcome: 'Covered', requestedAt: null, effectiveAt: '2026-11-10T14:35:00Z', chainId: 'chain-1', members: [anchorMember], nearestBefore: null, nearestAfter: null, reason: null },
  restoreOnlyByDownload: false,
}
const coveredTarget = { outcome: 'Covered' as const, requestedAt: '2026-11-10T11:35:00Z', effectiveAt: '2026-11-10T11:35:00Z', chainId: 'chain-1', members: [anchorMember], nearestBefore: null, nearestAfter: null, reason: null }
const validPrecheck: RestorePlanPrecheckView = {
  precheckId: 'precheck-1', outcome: 'Valid', reason: null, chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB',
  requestedAt: '2026-11-10T11:35:00Z', effectiveAt: '2026-11-10T11:35:00Z',
  parts: [
    { ordinal: 1, artifactId: 'full-1', backupType: 'Full', firstLsn: 100, lastLsn: 120, at: '2026-11-10T06:00:00Z' },
    { ordinal: 2, artifactId: 'log-1', backupType: 'TransactionLog', firstLsn: 121, lastLsn: 150, at: '2026-11-10T14:35:00Z' },
  ],
  nearestBefore: null, nearestAfter: null, requiresConfirmation: false,
}
const targets: RestoreTargetsResponse = {
  artifactId: 'anchor-1', sourceDatabase: 'SalesDB', backupType: 'Full', sizeBytes: 1000,
  agents: [{ agentId: 'agent-a', hostName: 'SQL Agent', status: 'Active', connectivity: 'online', canRestore: true, canPrecheck: true, canDiscover: true, sourceEligible: true, sourceAccess: 'Central', rejectionCode: null, canVerify: false }],
  targets: [{ jobId: 'job-1', jobName: 'ERP backup', agentId: 'agent-a', database: 'SalesDB', target: { host: 'sql.local', port: 1433, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false } }],
  engine: 'mssql',
}
const anchorPrecheckView: RestoreView = {
  id: 'anchor-precheck-1', artifactId: 'anchor-1', replicaId: 'replica-1', agentId: 'agent-a',
  status: 'Succeeded', mode: 'NewDatabase', overwritePolicy: 'Forbidden', sourceAccess: 'CentralStorage',
  databaseName: 'SalesDB_restored', target: targets.targets[0]!.target,
  options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true },
  createdAt: '2026-11-10T11:00:00Z', startedAt: null, completedAt: '2026-11-10T11:00:01Z',
  cancellationRequestedAt: null, failureCode: null, targetState: 'NotModified',
  progress: { stage: 'Completed', percent: 100, at: '2026-11-10T11:00:01Z' }, replicaPinned: false,
  result: { preCheck: [{ checkId: 'restore.disk-space', status: 'Passed', reasonCode: 'ok', message: 'Enough.' }], warnings: [], checksumVerified: true, backupVerified: true },
  attempts: [], purpose: 'Precheck', precheckId: null,
}

function mount(initialAt?: string, earliestAt?: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[`/tenants/tenant-a/backup-jobs/job-1/restore`]}>
    <Routes>
      <Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestoreWizard tenantId="tenant-a" job={job} initialAt={initialAt} earliestAt={earliestAt} />} />
      <Route path="/tenants/:tenantId/restores/:id" element={<p>Geri yükleme açıldı</p>} />
    </Routes>
  </MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-15T12:00:00Z'))
  setViewport(true)
  vi.mocked(ChainApi.getRestoreTargets).mockResolvedValue(targets)
  vi.mocked(ChainApi.getRestore).mockImplementation(async (_tenantId, id) => id === 'anchor-precheck-1' ? anchorPrecheckView : ({ id } as RestoreView))
  vi.mocked(ChainApi.startRestorePrecheck).mockResolvedValue(anchorPrecheckView)
  vi.mocked(ChainApi.startRestoreDiscovery).mockResolvedValue({} as never)
  vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
    if (params.latest) return latestResolution
    if (params.at) return { paths, target: coveredTarget, restoreOnlyByDownload: false }
    return { paths, target: null, restoreOnlyByDownload: false }
  })
  vi.mocked(ChainApi.precheckChainRestore).mockResolvedValue(validPrecheck)
  vi.mocked(ChainApi.startChainRestore).mockResolvedValue({ ...anchorPrecheckView, id: 'restore-1', purpose: 'Execution' })
})

afterEach(() => { cleanup(); vi.useRealTimers() })
async function chooseLatest() {
  await screen.findByText(/17:35 \(UTC\+03:00\)/)
  fireEvent.click(screen.getByRole('radio', { name: /En son hal/ }))
}
async function continueFromTarget() {
  const button = () => screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement
  await waitFor(() => expect(button().disabled).toBe(false))
  fireEvent.click(button())
  await screen.findByText('Hedef sunucu ön kontrolü')
  await waitFor(() => expect(button().disabled).toBe(false))
  fireEvent.click(button())
  await act(async () => {})
}

describe('chain restore wizard', () => {
  it('sends a whole-second UTC instant and lists the backups used before start', async () => {
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '14:35:07' } })
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    expect(await axe.run(document.body, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((r) => r.violations)).toEqual([])
    fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(screen.getByText('100 - 120')).toBeTruthy()
    expect(screen.getByText('full-1')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Geri yüklemeyi başlat' }))
    await waitFor(() => expect(ChainApi.startChainRestore).toHaveBeenCalledWith('tenant-a', 'job-1', expect.objectContaining({ precheckId: 'precheck-1' }), expect.any(String)))
    expect(await screen.findByText('Geri yükleme açıldı')).toBeTruthy()
  })
  it('fills a valid default time when the day is fully covered', async () => {
    const dayPaths: RestorePointResolution['paths'] = [{
      ...paths[0]!, earliestAt: '2026-11-10T21:00:00Z', latestAt: '2026-11-11T21:00:00Z',
      ranges: [{ earliestAt: '2026-11-10T21:00:00Z', latestAt: '2026-11-11T21:00:00Z' }],
    }]
    vi.mocked(ChainApi.getRestorePoints).mockResolvedValue({
      paths: dayPaths, target: { outcome: 'Covered', requestedAt: null, effectiveAt: '2026-11-11T10:00:00Z', chainId: 'chain-1', members: [], nearestBefore: null, nearestAfter: null, reason: null },
      restoreOnlyByDownload: false,
    })
    mount()
    await waitFor(() => expect(screen.getByRole('radio', { name: /Belirli bir an/ })).toBeTruthy())
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    await screen.findByText('Bütün gün, her an')
    expect((screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }) as HTMLInputElement).value).toBe('00:00:00')
    expect(screen.queryByText('Saati saat:dakika:saniye olarak yazın, örneğin 14:30:00.')).toBeNull()
  })
  it('uses the resolved chain anchor for a moment in an older chain', async () => {
    const olderPaths: RestorePointResolution['paths'] = [
      { ...paths[0]!, chainId: 'chain-new', anchorArtifactId: 'anchor-new', earliestAt: '2026-11-10T21:00:00Z', latestAt: '2026-11-10T22:00:00Z',
        ranges: [{ earliestAt: '2026-11-10T21:00:00Z', latestAt: '2026-11-10T22:00:00Z' }] },
      { ...paths[0]!, chainId: 'chain-old', anchorArtifactId: 'anchor-old', earliestAt: '2026-11-09T06:00:00Z', latestAt: '2026-11-09T14:35:00Z',
        ranges: [{ earliestAt: '2026-11-09T06:00:00Z', latestAt: '2026-11-09T14:35:00Z' }] },
    ]
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.latest) return { paths: olderPaths, target: { outcome: 'Covered', requestedAt: null, effectiveAt: '2026-11-10T22:00:00Z', chainId: 'chain-new', members: [{ ...anchorMember, artifactId: 'anchor-new' }], nearestBefore: null, nearestAfter: null, reason: null }, restoreOnlyByDownload: false }
      if (params.at) return { paths: olderPaths, target: { ...coveredTarget, members: [{ ...anchorMember, artifactId: 'anchor-old' }], requestedAt: params.at, effectiveAt: params.at, chainId: 'chain-old' }, restoreOnlyByDownload: false }
      return { paths: olderPaths, target: null, restoreOnlyByDownload: false }
    })
    mount('2026-11-09T11:35:00Z')
    await waitFor(() => expect(ChainApi.getRestoreTargets).toHaveBeenLastCalledWith('tenant-a', 'anchor-old', expect.anything()))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Devam et →' })) })
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Yerine geç/ })) })
    expect(ChainApi.startRestoreDiscovery).toHaveBeenCalledWith('tenant-a', 'anchor-old', expect.anything(), expect.any(String))
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Devam et →' })) })
    await screen.findByText('Hedef sunucu ön kontrolü')
    expect(ChainApi.startRestorePrecheck).toHaveBeenCalledWith('tenant-a', 'anchor-old', expect.anything(), expect.any(String))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Devam et →' })) })
    await waitFor(() => expect(ChainApi.precheckChainRestore).toHaveBeenCalledWith('tenant-a', 'job-1', expect.objectContaining({ anchorPrecheckId: 'anchor-precheck-1' })))
  })
  it('never asks for more than the server limit when paging back to an old window', async () => {
    mount(undefined, '2020-01-01T00:00:00Z')
    await screen.findByRole('radio', { name: /Belirli bir an/ })
    const initialFrom = vi.mocked(ChainApi.getRestorePoints).mock.calls.find(call => !call[2].latest && !call[2].at)![2].from
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    fireEvent.click(await screen.findByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' }))
    await waitFor(() => expect(vi.mocked(ChainApi.getRestorePoints).mock.calls.some(call =>
      !call[2].latest && !call[2].at && Date.parse(call[2].from) < Date.parse(initialFrom))).toBe(true))
    for (const call of vi.mocked(ChainApi.getRestorePoints).mock.calls) {
      const { from, to } = call[2]
      expect(Date.parse(to) - Date.parse(from)).toBeLessThanOrEqual(366 * 86_400_000)
    }
  })




  it('shows a plain precheck reason when the source time zone is unknown', async () => {
    vi.mocked(ChainApi.precheckChainRestore).mockRejectedValueOnce(new ApiError(409, { error: 'source-time-zone-unknown' }))
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    await screen.findByText('Bu yedek için kaynak sunucunun saat dilimi bilinmiyor, bu yüzden belirli bir ana dönülemez. En son hali seçin ya da yeni bir tam yedek alın.')
    expect(screen.queryByText('source-time-zone-unknown')).toBeNull()
  })

  it('shows the fresh precheck and asks again when the plan changed before start', async () => {
    const fresh: RestorePlanPrecheckView = { ...validPrecheck, precheckId: 'precheck-2', outcome: 'Changed', reason: 'newer-log', requiresConfirmation: true,
      parts: [...validPrecheck.parts, { ordinal: 3, artifactId: 'log-2', backupType: 'TransactionLog', firstLsn: 151, lastLsn: 180, at: '2026-11-10T15:00:00Z' }] }
    vi.mocked(ChainApi.startChainRestore)
      .mockRejectedValueOnce(new ApiError(409, { error: 'plan_changed', precheck: fresh }))
      .mockResolvedValueOnce({ id: 'restore-2' } as never)
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    await screen.findByText('Kullanılacak yedekler')
    fireEvent.click(screen.getByRole('button', { name: 'Geri yüklemeyi başlat' }))
    await screen.findByText('Kontrolden sonra yeni bir işlem günlüğü yedeği eklendi.')
    expect(screen.getByText('1 tam yedek (10 Kas 2026 09:00), 2 işlem günlüğü yedeği (17:35 ile 18:00 arası)')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Yeni planı onayla ve başlat' }))
    await waitFor(() => expect(ChainApi.startChainRestore).toHaveBeenLastCalledWith('tenant-a', 'job-1', expect.objectContaining({ precheckId: 'precheck-2' }), expect.any(String)))
  })

  it('summarizes a long chain in one sentence with counts and first/last times', async () => {
    const logs = Array.from({ length: 23 }, (_, index) => ({
      ordinal: index + 3, artifactId: `log-${index}`, backupType: 'TransactionLog',
      firstLsn: 100 + index, lastLsn: 101 + index,
      at: new Date(Date.UTC(2026, 10, 10, 4, 15 + index * 10)).toISOString(),
    }))
    vi.mocked(ChainApi.precheckChainRestore).mockResolvedValueOnce({ ...validPrecheck, effectiveAt: '2026-11-10T08:00:00Z',
      parts: [
        { ordinal: 1, artifactId: 'full-1', backupType: 'Full', firstLsn: 1, lastLsn: 2, at: '2026-11-09T23:00:00Z' },
        { ordinal: 2, artifactId: 'diff-1', backupType: 'Differential', firstLsn: 3, lastLsn: 4, at: '2026-11-10T05:00:00Z' },
        ...logs,
      ],
    })
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    await screen.findByText('Kullanılacak yedekler')
    expect(screen.getByText('1 tam yedek (10 Kas 2026 02:00), 1 fark yedeği (10 Kas 2026 08:00), 23 işlem günlüğü yedeği (07:15 ile 10:55 arası)')).toBeTruthy()
    expect(screen.queryByText(/25\. parça LSN aralığı/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(screen.getByText(/25\. parça LSN aralığı/)).toBeTruthy()
  })

  it('opens with the time of the backup chosen when arriving from a log backup detail', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/backup-jobs/job-1/restore?at=2026-11-10T11:35:07.000Z']}>
      <Routes><Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestoreWizard tenantId="tenant-a" job={job} initialAt="2026-11-10T11:35:07.000Z" />} /></Routes>
    </MemoryRouter></QueryClientProvider>)
    await screen.findByRole('textbox', { name: 'Saat (saniyesiyle)' })
    expect((screen.getByRole('radio', { name: /Belirli bir an/ }) as HTMLInputElement).checked).toBe(true)
    expect((screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }) as HTMLInputElement).value).toBe('14:35:07')
  })
  it('confirms a repeated DST hour once with the moment shown once', async () => {
    const nyJob = { ...job, plan: { entries: [{ ...job.plan!.entries[0]!, schedule: { ...job.plan!.entries[0]!.schedule, timeZone: 'America/New_York' } }] } } as BackupJob
    const dstPaths = [{ ...paths[0]!, earliestAt: '2026-11-01T04:00:00Z', latestAt: '2026-11-01T18:00:00Z' }]
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.at) return { paths: dstPaths, target: { outcome: 'Covered', requestedAt: params.at, effectiveAt: params.at, chainId: 'chain-1', members: [anchorMember], nearestBefore: null, nearestAfter: null, reason: null }, restoreOnlyByDownload: false }
      return { paths: dstPaths, target: null, restoreOnlyByDownload: false }
    })
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/backup-jobs/job-1/restore']}>
      <Routes><Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestoreWizard tenantId="tenant-a" job={nyJob} />} /></Routes>
    </MemoryRouter></QueryClientProvider>)
    await screen.findByText(/13:00 \(UTC-05:00\)/)
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '01:30:00' } })
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    expect(screen.getByText('Saat değişiminde geri yükleme anını onayla')).toBeTruthy()
    expect(screen.getByText(/01:30:00 \(UTC-04:00\)/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Bu anı onayla' }))
    expect(await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })).toBeTruthy()
  })
  it('returns to the moment step when the precheck answers 200 with an invalid plan', async () => {
    vi.mocked(ChainApi.precheckChainRestore).mockResolvedValueOnce({
      precheckId: null, outcome: 'Invalid', reason: 'source-time-zone-unknown', chainId: null, anchorArtifactId: null,
      databaseName: null, requestedAt: null, effectiveAt: null, parts: [],
      nearestBefore: { earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T11:00:00Z' },
      nearestAfter: null, requiresConfirmation: false,
    })
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    expect(await screen.findByRole('heading', { name: 'Hangi ana?' })).toBeTruthy()
    expect(screen.getByText(/Bu yedek için kaynak sunucunun saat dilimi bilinmiyor/)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'En son hali seç' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: /Önceki en yakın an/ })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Geri yüklemeyi başlat' })).toBeNull()
  })

  it('stays actionable when a 409 fresh plan is invalid', async () => {
    const invalidFresh: RestorePlanPrecheckView = { ...validPrecheck, precheckId: null, outcome: 'Invalid', reason: 'path-removed', parts: [] }
    vi.mocked(ChainApi.startChainRestore).mockRejectedValueOnce(new ApiError(409, { error: 'plan_changed', precheck: invalidFresh }))
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    await screen.findByText('Kullanılacak yedekler')
    fireEvent.click(screen.getByRole('button', { name: 'Geri yüklemeyi başlat' }))
    expect(await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })).toBeTruthy()
    expect(screen.getByText('Seçtiğiniz ana artık dönülemiyor. Başka bir an seçin.')).toBeTruthy()
  })

  it('shows the effective moment from the precheck when a new backup arrives before approval', async () => {
    const freshMoment = '2026-11-10T15:00:00Z'
    vi.mocked(ChainApi.precheckChainRestore).mockResolvedValueOnce({ ...validPrecheck, effectiveAt: freshMoment, requestedAt: freshMoment })
    mount()
    await chooseLatest()
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    await screen.findByText('Kullanılacak yedekler')
    expect(screen.getByText(/18:00:00 \(UTC\+03:00\)/)).toBeTruthy()
    expect(screen.queryByText(/17:35:00 \(UTC\+03:00\)/)).toBeNull()
  })

  it('formats a calendar day without shifting it to the previous day in New York', () => {
    const output = execFileSync('bun', ['-e', 'import { formatDay } from "./src/lib/format.ts"; console.log(formatDay("2026-11-10"))'],
      { env: { ...process.env, TZ: 'America/New_York' }, encoding: 'utf8' })
    expect(output.trim()).toContain('10 Kasım')
  })

  it('sends trustServerCertificate true on the first trust confirmation', async () => {
    const untrusted: RestoreView = { ...anchorPrecheckView, id: 'anchor-precheck-1', status: 'Failed', failureCode: 'ServerCertificateUntrusted',
      result: { ...anchorPrecheckView.result, preCheck: [{ checkId: 'restore.disk-space', status: 'Failed', reasonCode: 'ServerCertificateUntrusted', message: 'Untrusted' }] } }
    vi.mocked(ChainApi.getRestore).mockResolvedValue(untrusted)
    vi.mocked(ChainApi.startRestorePrecheck).mockImplementation(async (_tenantId, _artifactId, request) =>
      request.target.trustServerCertificate ? anchorPrecheckView : untrusted)
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.latest) return latestResolution
      if (params.at) return { paths, target: coveredTarget, restoreOnlyByDownload: false }
      return { paths, target: null, restoreOnlyByDownload: false }
    })
    mount()
    await chooseLatest()
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    fireEvent.click(await screen.findByText('Bu sunucunun sertifikasına yine de güven'))
    fireEvent.click(await screen.findByRole('button', { name: 'Güven ve yeniden dene' }))
    await waitFor(() => expect(ChainApi.startRestorePrecheck).toHaveBeenLastCalledWith('tenant-a', 'anchor-1',
      expect.objectContaining({ target: expect.objectContaining({ trustServerCertificate: true }) }), expect.any(String)))
  })

  it('does not fall back to another path anchor when the resolved target has no members', async () => {
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.latest) return { ...latestResolution, target: { ...latestResolution.target!, members: [] } }
      return { paths, target: null, restoreOnlyByDownload: false }
    })
    mount()
    await chooseLatest()
    await waitFor(() => expect(ChainApi.getRestoreTargets).not.toHaveBeenCalled())
  })

  it('loads older months and confirms a restore in a month two pages back', async () => {
    const zone = 'Europe/Istanbul'
    const current = wallClock(new Date(), zone).day
    const monthDay = (offset: number) => {
      const date = new Date(Number(current.slice(0, 4)), Number(current.slice(5, 7)) - 1 + offset, 10)
      return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-10`
    }
    const days = [monthDay(0), monthDay(-1), monthDay(-2)]
    const atOf = (day: string) => resolveLocalTime(day, '02:00:00', zone)[0]!.utc
    const fulls = days.map((day, index) => ({ day, at: atOf(day), artifactId: `anchor-${index}` }))
    const pathFor = (full: typeof fulls[number]): RestorePointResolution['paths'][number] => ({
      ...paths[0]!, chainId: `chain-${full.artifactId}`, anchorArtifactId: full.artifactId,
      earliestAt: full.at, latestAt: full.at,
      ranges: [{ earliestAt: full.at, latestAt: full.at }],
    })
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      const from = Date.parse(params.from)
      const to = Date.parse(params.to)
      const inWindow = fulls.filter((full) => Date.parse(full.at) >= from && Date.parse(full.at) <= to)
      const found = params.at ? fulls.find((full) => full.at === params.at) : undefined
      return {
        paths: (params.at ? found ? [pathFor(found)] : [] : inWindow.map(pathFor)),
        target: found ? { outcome: 'Covered', requestedAt: params.at!, effectiveAt: params.at!, chainId: `chain-${found.artifactId}`,
          members: [{ ...anchorMember, artifactId: found.artifactId }], nearestBefore: null, nearestAfter: null, reason: null } : null,
        restoreOnlyByDownload: false,
      }
    })
    mount()
    await screen.findByRole('radio', { name: /En son hal/ })
    fireEvent.click(screen.getByRole('radio', { name: /En son hal/ }))
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    const previous = () => screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' })
    fireEvent.click(previous())
    fireEvent.click(previous())
    const older = fulls[2]!
    await waitFor(() => expect(vi.mocked(ChainApi.getRestorePoints).mock.calls.some(call =>
      Date.parse(call[2].from) <= Date.parse(older.at) && Date.parse(call[2].to) >= Date.parse(older.at) && !call[2].at && !call[2].latest)).toBe(true))
    const dayButton = await screen.findByRole('button', { name: `${formatDay(older.day)}, geri yükleme noktası var` })
    expect((dayButton as HTMLButtonElement).disabled).toBe(false)
    fireEvent.click(dayButton)
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '02:00:00' } })
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    await screen.findByRole('heading', { name: 'Nereye ve nasıl geri yüklensin?' })
    await continueFromTarget()
    fireEvent.click(await screen.findByRole('button', { name: 'Geri yüklemeyi başlat' }))
    await waitFor(() => expect(ChainApi.startChainRestore).toHaveBeenCalledWith('tenant-a', 'job-1',
      expect.objectContaining({ precheckId: 'precheck-1' }), expect.any(String)))
  })

})
function mountMonthFixture() {
  const zone = 'Europe/Istanbul'
  const current = wallClock(new Date(Math.max(Date.now(), Date.parse('2026-12-10T12:00:00Z'))), zone).day
  const monthDay = (offset: number, day = 10) => {
    const date = new Date(Number(current.slice(0, 4)), Number(current.slice(5, 7)) - 1 + offset, day)
    return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(day).padStart(2, '0')}`
  }
  const days = [monthDay(0), monthDay(-2)]
  const atOf = (day: string) => resolveLocalTime(day, '02:00:00', zone)[0]!.utc
  const fulls = days.map((day, index) => ({ day, at: atOf(day), artifactId: `anchor-${index}` }))
  const pathFor = (full: typeof fulls[number]): RestorePointResolution['paths'][number] => ({
    ...paths[0]!, chainId: `chain-${full.artifactId}`, anchorArtifactId: full.artifactId,
    earliestAt: full.at, latestAt: full.at, ranges: [{ earliestAt: full.at, latestAt: full.at }],
  })
  vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
    const from = Date.parse(params.from)
    const to = Date.parse(params.to)
    const inWindow = fulls.filter((full) => Date.parse(full.at) >= from && Date.parse(full.at) <= to)
    const found = params.at ? fulls.find((full) => full.at === params.at) : undefined
    return {
      paths: params.latest ? [pathFor(fulls[0]!)] : params.at ? found ? [pathFor(found)] : [] : inWindow.map(pathFor),
      target: params.latest
        ? { outcome: 'Covered', requestedAt: null, effectiveAt: fulls[0]!.at, chainId: `chain-${fulls[0]!.artifactId}`,
          members: [{ ...anchorMember, artifactId: fulls[0]!.artifactId }], nearestBefore: null, nearestAfter: null, reason: null }
        : found ? { outcome: 'Covered', requestedAt: params.at!, effectiveAt: params.at!, chainId: `chain-${found.artifactId}`,
          members: [{ ...anchorMember, artifactId: found.artifactId }], nearestBefore: null, nearestAfter: null, reason: null } : null,
      restoreOnlyByDownload: false,
    }
  })
  return { fulls, zone, monthDay }
}

describe('chain restore wizard month paging', () => {
  it('keeps the calendar and pages on through an empty month to a day with points', async () => {
    const { fulls } = mountMonthFixture()
    mount()
    await screen.findByRole('radio', { name: /En son hal/ })
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    const previous = () => screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' })
    fireEvent.click(previous())
    await waitFor(() => expect(vi.mocked(ChainApi.getRestorePoints).mock.calls.some(call =>
      !call[2].latest && !call[2].at && Date.parse(call[2].from) > Date.parse(fulls[1]!.at) && Date.parse(call[2].to) < Date.parse(fulls[0]!.at))).toBe(true))
    await waitFor(() => expect(screen.queryByText('Yükleniyor…')).toBeNull())
    expect(screen.queryByText('Bu iş için henüz geri yüklenebilir bir yedek yok.')).toBeNull()
    fireEvent.click(previous())
    const dayButton = await screen.findByRole('button', { name: `${formatDay(fulls[1]!.day)}, geri yükleme noktası var` })
    expect((dayButton as HTMLButtonElement).disabled).toBe(false)
  })

  it('keeps the latest moment from the latest query while paging', async () => {
    const { fulls } = mountMonthFixture()
    const latest = formatInstant(fulls[0]!.at, 'Europe/Istanbul')
    mount()
    await screen.findByText(latest)
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    const latestText = () => screen.getByRole('radio', { name: /En son hal/ }).closest('label')?.textContent ?? ''
    expect(latestText()).toContain(latest)
    fireEvent.click(screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' }))
    await waitFor(() => expect(vi.mocked(ChainApi.getRestorePoints).mock.calls.some(call => !call[2].latest && !call[2].at)).toBe(true))
    expect(latestText()).toContain(latest)
  })

  it('says when a month has no restore points, clears the old day and time, and disables Continue', async () => {
    const { fulls, monthDay } = mountMonthFixture()
    mount(undefined, monthDay(-2))
    fireEvent.click(await screen.findByRole('radio', { name: /Belirli bir an/ }))
    await screen.findByText('Yalnızca 02:00 anı')
    await waitFor(() => expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(false))
    const previous = () => screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' })
    const before = vi.mocked(ChainApi.getRestorePoints).mock.calls.length
    fireEvent.click(previous())
    await waitFor(() => expect(vi.mocked(ChainApi.getRestorePoints).mock.calls.slice(before).some(call =>
      !call[2].latest && !call[2].at && Date.parse(call[2].from) > Date.parse(fulls[1]!.at) && Date.parse(call[2].to) < Date.parse(fulls[0]!.at))).toBe(true))
    expect(await screen.findByText('Bu ayda geri yükleme noktası yok.')).toBeTruthy()
    expect((screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }) as HTMLInputElement).value).toBe('')
    expect(screen.queryByText(formatDay(fulls[0]!.day))).toBeNull()
    expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('stops paging at the earliest restorable month and at the latest point month', async () => {
    const { monthDay } = mountMonthFixture()
    mount(undefined, monthDay(-2))
    await screen.findByRole('radio', { name: /En son hal/ })
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    const previous = () => screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Önceki ay' }) as HTMLButtonElement
    const next = () => screen.getByRole('button', { name: 'Geri yükleme noktaları olan günler Sonraki ay' }) as HTMLButtonElement
    fireEvent.click(previous())
    fireEvent.click(previous())
    await waitFor(() => expect(previous().disabled).toBe(true))
    expect(next().disabled).toBe(false)
    fireEvent.click(next())
    fireEvent.click(next())
    await waitFor(() => expect(next().disabled).toBe(true))
    expect(previous().disabled).toBe(false)
  })
  it('shows the ranges of another day in the shown month before the target answer arrives', async () => {
    const zone = 'Europe/Istanbul'
    const latestDay = wallClock(new Date(Math.max(Date.now(), Date.parse('2026-12-10T12:00:00Z'))), zone).day
    const firstDay = `${latestDay.slice(0, 7)}-10`
    const secondDay = `${latestDay.slice(0, 7)}-12`
    const momentOf = (day: string, time: string) => resolveLocalTime(day, time, zone)[0]!.utc
    const firstAt = momentOf(firstDay, '02:00:00')
    const secondAt = momentOf(secondDay, '05:00:00')
    const pathFor = (at: string) => ({ ...paths[0]!, earliestAt: at, latestAt: at, ranges: [{ earliestAt: at, latestAt: at }] })
    let targetCalls = 0
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.latest) return { paths: [pathFor(firstAt)], target: null, restoreOnlyByDownload: false }
      if (params.at) {
        const first = targetCalls++ === 0
        if (!first) return new Promise(() => {})
        return { paths: [pathFor(firstAt)], target: null, restoreOnlyByDownload: false }
      }
      const found = [firstAt, secondAt].filter((at) => Date.parse(at) >= Date.parse(params.from) && Date.parse(at) <= Date.parse(params.to))
      return { paths: found.map(pathFor), target: null, restoreOnlyByDownload: false }
    })
    mount()
    fireEvent.click(await screen.findByRole('radio', { name: /Belirli bir an/ }))
    await screen.findByText('Yalnızca 02:00 anı')
    fireEvent.click(await screen.findByRole('button', { name: `${formatDay(secondDay)}, geri yükleme noktası var` }))
    expect(screen.getByText('Yalnızca 05:00 anı')).toBeTruthy()
    expect(screen.queryByText('Bu günde geri yükleme noktası yok.')).toBeNull()
  })

  it('keeps latest preselected by default and preserves a chosen moment in the URL across reload', async () => {
    const seen = { search: '' }
    function LocationObserver() {
      seen.search = useLocation().search
      return null
    }
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const first = render(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/backup-jobs/job-1/restore']}>
      <LocationObserver />
      <Routes><Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestoreWizard tenantId="tenant-a" job={job} />} /></Routes>
    </MemoryRouter></QueryClientProvider>)
    await screen.findByText(/17:35 \(UTC\+03:00\)/)
    expect((screen.getByRole('radio', { name: /En son hal/ }) as HTMLInputElement).checked).toBe(true)
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '14:35:07' } })
    await waitFor(() => expect(seen.search).toBe('?at=2026-11-10T11%3A35%3A07.000Z'))
    first.unmount()

    const reloadedSearch = seen.search
    const reloadedAt = new URLSearchParams(reloadedSearch).get('at') ?? undefined
    const client2 = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(<QueryClientProvider client={client2}><MemoryRouter initialEntries={[`/tenants/tenant-a/backup-jobs/job-1/restore${reloadedSearch}`]}>
      <LocationObserver />
      <Routes><Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestoreWizard tenantId="tenant-a" job={job} initialAt={reloadedAt} />} /></Routes>
    </MemoryRouter></QueryClientProvider>)
    await screen.findByRole('textbox', { name: 'Saat (saniyesiyle)' })
    expect((screen.getByRole('radio', { name: /Belirli bir an/ }) as HTMLInputElement).checked).toBe(true)
    expect((screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }) as HTMLInputElement).value).toBe('14:35:07')

    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '99:99:99' } })
    await waitFor(() => expect(seen.search).toBe('?moment=specific'))
    fireEvent.click(screen.getByRole('radio', { name: /En son hal/ }))
    await waitFor(() => expect(seen.search).toBe(''))
  })

  it('hides the refusal box when a refused time becomes invalid', async () => {
    vi.mocked(ChainApi.getRestorePoints).mockImplementation(async (_tenantId, _jobId, params) => {
      if (params.latest) return latestResolution
      if (params.at) return {
        paths,
        target: { outcome: 'Uncovered', requestedAt: params.at, effectiveAt: null, chainId: null, members: [],
          nearestBefore: { earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T14:35:00Z' },
          nearestAfter: null, reason: 'after-coverage' },
        restoreOnlyByDownload: false,
      }
      return { paths, target: null, restoreOnlyByDownload: false }
    })
    mount()
    await screen.findByText(/17:35 \(UTC\+03:00\)/)
    fireEvent.click(screen.getByRole('radio', { name: /Belirli bir an/ }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '20:00:00' } })
    expect(await screen.findByText('Seçilen an geri yüklenemez')).toBeTruthy()
    fireEvent.change(screen.getByRole('textbox', { name: 'Saat (saniyesiyle)' }), { target: { value: '25:00:00' } })
    expect(screen.queryByText('Seçilen an geri yüklenemez')).toBeNull()
  })
})
