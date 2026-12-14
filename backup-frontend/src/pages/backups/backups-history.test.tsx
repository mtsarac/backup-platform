import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { render } from '@/test/render'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { setViewport } from '@/test/viewport'
import { makeRun } from '@/features/backups/test-data'
import type { BackupRunFilters, BackupRunPage } from '@/features/backups/types'
import type { RestoreFilters, RestorePage, RestoreView } from '@/features/restores/types'
import { changeLanguage } from '@/lib/i18n/runtime'
import { BackupsPage } from './backups-page'

const state = vi.hoisted(() => ({
  runFilters: [] as BackupRunFilters[],
  restoreFilters: [] as RestoreFilters[],
  runs: undefined as BackupRunPage | undefined,
  restores: undefined as RestorePage | undefined,
}))
vi.mock('@tanstack/react-query', async importOriginal => ({ ...await importOriginal<typeof import('@tanstack/react-query')>(), useQueryClient: () => ({ refetchQueries: vi.fn() }) }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backups/hooks', () => ({ useBackups: (filters: BackupRunFilters) => { state.runFilters.push(filters); return { data: state.runs, isPending: false, isFetching: false, error: null, refetch: vi.fn() } } }))
vi.mock('@/features/restores/hooks', () => ({ useRestores: (filters: RestoreFilters) => { state.restoreFilters.push(filters); return { data: state.restores, isPending: false, isFetching: false, error: null, refetch: vi.fn() } } }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: [{ id: 'job-id', name: 'Günlük SQL yedeği' }], isPending: false, error: null }) }))
vi.mock('@/features/agents/hooks', () => ({ useAgents: () => ({ data: [{ agentId: 'agent-id', hostName: 'SQL ajanı' }], isPending: false, error: null }) }))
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
  setFeatureFlags({ sizeAnomaly: true })
  setViewport(true)
  state.runFilters = []
  state.restoreFilters = []
  state.runs = {
    items: [
      succeededRun(),
      makeRun({ id: 'run-old', status: 'Failed', jobName: 'Haftalık iş', reasonCode: 'AgentLost', createdAt: '2026-10-05T08:00:00Z', startedAt: '2026-10-05T08:01:00Z', completedAt: '2026-10-05T08:02:00Z' }),
    ],
    totalCount: 3, page: 1, pageSize: 25,
  }
  state.restores = { items: [makeRestore()], totalCount: 1, page: 1, pageSize: 25 }
})

afterEach(() => changeLanguage('tr'))

describe('backup history list', () => {
  it('groups backup and restore entries by day, newest first, with time, computer, kind, status, size and duration', async () => {
    const { container } = render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    for (const name of ['Saat', 'Başlık', 'Bilgisayar', 'Tür', 'Durum', 'Boyut', 'Süre']) {
      expect(screen.getAllByRole('columnheader', { name }).length).toBeGreaterThan(0)
    }
    expect(screen.getByRole('heading', { name: /6 Ekim 2026/ })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: /5 Ekim 2026/ })).toBeInTheDocument()
    const rows = screen.getAllByRole('row').filter((row) => !row.textContent?.startsWith('Saat'))
    expect(rows[0]).toHaveTextContent('UygulamaDB')
    expect(rows[0]).toHaveTextContent('Geri yükleme')
    expect(rows[0]).toHaveTextContent('SQL ajanı')
    expect(rows[0]).toHaveTextContent('Başarılı')
    expect(rows[0]).toHaveTextContent('3 dk 0 sn')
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
    await userEvent.click(screen.getByRole('button', { name: 'Günlük SQL yedeği' }))
    const dialog = await screen.findByRole('dialog', { name: /Günlük SQL yedeği/ })
    expect(within(dialog).getByText(/artifact block artifact-1/)).toBeInTheDocument()
    expect(within(dialog).getByText('SQL ajanı')).toBeInTheDocument()
    expect(within(dialog).getByRole('link', { name: 'Geri yükle' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new/restore')
    expect(within(dialog).getByRole('link', { name: /aç/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-new')
  })

  it('shows the failure reason in the sheet for a failed backup', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await userEvent.click(screen.getByRole('button', { name: 'Haftalık iş' }))
    const dialog = await screen.findByRole('dialog', { name: /Haftalık iş/ })
    expect(dialog).toHaveTextContent(/bilgisayarı bağlantısı kaybedildi/)
    expect(within(dialog).queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
  })

  it('opens restore details in the sheet with target facts and a link to the restore detail', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    await userEvent.click(screen.getByRole('button', { name: 'UygulamaDB' }))
    const dialog = await screen.findByRole('dialog', { name: /UygulamaDB/ })
    expect(dialog).toHaveTextContent(/Yeni (Database|veritabanı)/)
    expect(within(dialog).getByText('SQL ajanı')).toBeInTheDocument()
    expect(within(dialog).getByRole('link', { name: /aç/ })).toHaveAttribute('href', '/tenants/tenant-a/restores/restore-1')
  })

  it('filters by kind from the URL', () => {
    render(<MemoryRouter initialEntries={['/backup-runs?kind=restore']}><BackupsPage /></MemoryRouter>)
    expect(screen.getByRole('button', { name: 'UygulamaDB' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Günlük SQL yedeği' })).not.toBeInTheDocument()
    expect(state.restoreFilters.at(-1)).toMatchObject({ purpose: 'All', agentId: undefined })
  })

  it('does not send a backup-only status to the restores query and hides restore entries for it', () => {
    render(<MemoryRouter initialEntries={['/backup-runs?status=Paused']}><BackupsPage /></MemoryRouter>)
    expect(state.restoreFilters.at(-1)?.status).toBeUndefined()
    expect(screen.queryByRole('button', { name: 'UygulamaDB' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Günlük SQL yedeği' })).toBeInTheDocument()
  })

  it('shows the list in English', () => {
    changeLanguage('en')
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.getByRole('button', { name: 'UygulamaDB' })).toBeInTheDocument()
    const rows = screen.getAllByRole('row').slice(1)
    expect(rows[0]).toHaveTextContent('Restore')
    expect(rows[1]).toHaveTextContent('Backup')
    expect(screen.getAllByRole('columnheader', { name: 'Time' }).length).toBeGreaterThan(0)
    expect(screen.getAllByRole('columnheader', { name: 'Status' }).length).toBeGreaterThan(0)
  })

  it('on a phone shows entries as cards and the sheet without the restore action', async () => {
    setViewport(false)
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.getAllByRole('listitem').length).toBeGreaterThan(0)
    await userEvent.click(screen.getByRole('button', { name: 'Günlük SQL yedeği' }))
    const dialog = await screen.findByRole('dialog', { name: /Günlük SQL yedeği/ })
    expect(within(dialog).queryByRole('link', { name: 'Geri yükle' })).not.toBeInTheDocument()
  })
})
