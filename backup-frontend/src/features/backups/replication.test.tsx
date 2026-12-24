import { fireEvent, screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ReplicationHealth } from '@/features/artifacts/types'
import { makeRun } from '@/features/backups/test-data'
import type { BackupRun, BackupRunPage } from '@/features/backups/types'
import { BackupDetailPage } from '@/pages/backups/backup-detail-page'
import { BackupsPage } from '@/pages/backups/backups-page'
import { failureMessage } from '@/lib/api/failure-messages'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'
import { ReplicationBadge, ReplicationSection, ReplicationSummary } from './replication'

const state = vi.hoisted(() => ({
  run: undefined as BackupRun | undefined,
  page: undefined as BackupRunPage | undefined,
}))
vi.mock('@tanstack/react-query', async importOriginal => ({ ...await importOriginal<typeof import('@tanstack/react-query')>(), useQueryClient: () => ({ refetchQueries: vi.fn() }) }))
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof import('@/lib/api/client')>(), apiRequest: vi.fn(async (path: string) => path.endsWith('/storage-connections') ? { items: [] } : []) }))
vi.mock('@/features/storage/api')
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backups/hooks', () => ({
  useBackup: () => ({ data: state.run, isPending: false, error: null }),
  useBackupActions: () => ({
    retry: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    cancel: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    pause: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    resume: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
  }),
}))
vi.mock('@/features/backups/use-history-page', () => ({ useHistoryPage: () => ({ data: { runs: state.page?.items ?? [], restores: [], runsTotal: state.page?.totalCount ?? 0, restoresTotal: 0 }, isPending: false, isFetching: false, error: null, refetch: vi.fn() }) }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: [], isPending: false, error: null }) }))
vi.mock('@/features/agents/hooks', () => ({ useAgents: () => ({ data: [], isPending: false, error: null }) }))

const destination = (storageProvider: string, state: string, failureCode: string | null = null, isPrimary = false) => ({
  storageProvider, storageConnectionId: `${storageProvider}-id`, isPrimary, state, failureCode,
  failureReason: failureCode ? 'Yedek depolamaya yazılamadı.' : null, objectMayRemain: false, replicaId: state === 'Verified' ? `${storageProvider}-replica` : null, replicaStatus: state === 'Verified' ? 'Available' : null,
})

const healthOf = (status: ReplicationHealth['status'], verified: number, required = 2, destinations = [
  destination('central', 'Verified', null, true), destination('sftp', 'Verified'), destination('google-drive', 'Failed', 'StorageUnavailable'),
]): ReplicationHealth => ({ requiredVerifiedReplicas: required, verifiedReplicas: verified, destinationCount: 3, status, policySatisfied: verified >= required, destinations })

function renderDetail() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  state.run = undefined
  state.page = undefined
})

describe('replication compliance rendering', () => {
  it('explains quarantined conflicts without promising deletion or exposing backend exception text', () => {
    const conflict = { ...destination('sftp', 'Failed', 'TargetConflict'), replicaStatus: 'Quarantined', objectMayRemain: true, failureReason: 'provider-secret-exception' }
    render(<ReplicationSection replication={healthOf('Degraded', 2, 2, [conflict])} />)
    expect(screen.getByText(/Sahipliği doğrulanmadan silinmez/)).toBeInTheDocument()
    expect(screen.queryByText(/saklama süreci bu dosyayı da kaldırır/)).not.toBeInTheDocument()
    expect(screen.queryByText(/provider-secret-exception/)).not.toBeInTheDocument()
  })

  it.each([
    ['Healthy', 3, 'Kopyalar sağlam'],
    ['Degraded', 2, '1 kopya eksik'],
    ['InsufficientReplicas', 1, '2 kopya eksik'],
    ['Unavailable', 0, 'Sağlam kopya yok'],
  ] as const)('shows the backend status %s and the verified/required counts', (status, verified, label) => {
    render(<ReplicationSummary replication={healthOf(status, verified)} />)
    expect(screen.getByText(label)).toBeInTheDocument()
    expect(screen.getByText(`${verified} sağlam kopya var, 2 gerekli`)).toBeInTheDocument()
  })

  it('renders nothing for a legacy run or artifact without replication', () => {
    const { container } = render(<><ReplicationBadge replication={undefined} /><ReplicationSummary replication={null} /><ReplicationSection replication={null} /></>)
    expect(container).toBeEmptyDOMElement()
  })

  it('does not recompute the status from the counts', () => {
    render(<ReplicationBadge replication={{ ...healthOf('Degraded', 3), status: 'Degraded' }} />)
    expect(screen.getByText("Kopya koruması eksik")).toBeInTheDocument()
    expect(screen.queryByText("Kopyalar sağlam")).not.toBeInTheDocument()
  })

  it('lists each destination, naming the failed one with its reason next to the verified ones', () => {
    render(<ReplicationSection replication={healthOf('Degraded', 2)} />)
    const table = within(screen.getByRole('table', { name: 'Hedef sonuçları' }))
    expect(table.getAllByRole('row')).toHaveLength(4)
    expect(table.getAllByText('Doğrulandı')).toHaveLength(2)
    expect(table.getByText('Başarısız')).toBeInTheDocument()
    expect(table.getByText(failureMessage('StorageUnavailable'), { exact: false })).toBeInTheDocument()
    expect(table.queryByText(/Yedek depolamaya yazılamadı\./)).not.toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent('Yedek kullanılabilir; sağlam kopyalardan')
  })


  it('calls a copy that is there but unusable damaged, not missing', () => {
    const damaged = { ...destination('sftp', 'Deleted'), replicaStatus: 'Available' }
    render(<ReplicationSection replication={healthOf('Degraded', 2, 2, [destination('central', 'Verified', null, true), damaged, destination('local', 'Verified')])} />)
    expect(screen.getByText('1 kopya hasarlı')).toBeInTheDocument()
    expect(within(screen.getByRole('table', { name: 'Hedef sonuçları' })).getByText('Hasarlı')).toBeInTheDocument()
  })

  it('flags an object that may remain on a failed destination', () => {
    render(<ReplicationSection replication={healthOf('Degraded', 2, 2, [{ ...destination('sftp', 'Failed', 'StorageUnavailable'), objectMayRemain: true }, destination('central', 'Verified', null, true), destination('local', 'Verified')])} />)
    expect(screen.getByText(/tamamlanmamış bir dosya kalmış olabilir/)).toBeInTheDocument()
  })

  it('names the real cause behind a pending repair retry instead of the raw code', () => {
    const repair = { id: 'repair-1', artifactId: 'artifact-1', storageConnectionId: 'sftp-id', storageProvider: 'sftp', sourceReplicaId: 'rep-1', targetReplicaId: null, status: 'Pending', failureCode: null, failureReason: null, transferredBytes: 0, totalBytes: 1024, createdAt: '2026-10-11T12:00:00Z', startedAt: null, completedAt: null, cancellationRequestedAt: null, requestedByUserId: null, targetKey: null, attemptCount: 1, maxAttempts: 5, isExhausted: false, lastFailureCode: 'StorageHostKeyMismatch', nextRetryAt: '2026-10-11T12:05:00Z' }
    render(<ReplicationSection replication={healthOf('Degraded', 1, 2, [destination('sftp', 'Failed'), destination('central', 'Verified', null, true)])} repairs={[repair as never]} />)
    expect(screen.getByText(failureMessage('StorageHostKeyMismatch'), { exact: false })).toBeInTheDocument()
    expect(screen.queryByText(/\(StorageHostKeyMismatch\)/)).not.toBeInTheDocument()
  })

  it('names the automatic repair refusal when no repair was started for the destination', () => {
    const refused = { ...destination('sftp', 'Failed'), refusalCode: 'quota_exceeded', refusalAt: '2026-10-11T12:00:00Z' }
    render(<ReplicationSection replication={healthOf('Degraded', 1, 2, [refused, destination('central', 'Verified', null, true)])} />)
    expect(screen.getByText(/Otomatik onarım başlatılamadı/)).toBeInTheDocument()
    expect(screen.getByText(/Platform kendiliğinden yeniden dener/)).toBeInTheDocument()
    expect(screen.getByText(failureMessage('quota_exceeded', 'repairRefusal'), { exact: false })).toBeInTheDocument()
  })

  it('omits the retry sentence for a refusal that does not go away by itself', () => {
    const refused = { ...destination('sftp', 'Failed'), refusalCode: 'storage_connection_disabled', refusalAt: '2026-10-11T12:00:00Z' }
    render(<ReplicationSection replication={healthOf('Degraded', 1, 2, [refused, destination('central', 'Verified', null, true)])} />)
    expect(screen.getByText(/Otomatik onarım başlatılamadı/)).toBeInTheDocument()
    expect(screen.queryByText(/Platform kendiliğinden yeniden dener/)).not.toBeInTheDocument()
  })

  it('a Succeeded run with a degraded replication never shows a bare success', () => {
    state.run = makeRun({ status: 'Succeeded', replication: healthOf('Degraded', 2) })
    renderDetail()
    expect(screen.getAllByText('Başarılı').length).toBeGreaterThan(0)
    expect(screen.getAllByText("1 kopya eksik").length).toBeGreaterThan(0)
    fireEvent.click(screen.getByRole('tab', { name: "Kopyalar" }))
    expect(screen.getByRole('region', { name: "Kopyalar" })).toBeInTheDocument()
    const verdict = screen.getByText("1 kopya eksik")
    expect(screen.getByRole('region', { name: "Kopyalar" })).toContainElement(verdict)
    fireEvent.click(screen.getByRole('tab', { name: 'Özet' }))
    expect(screen.getByText("1 kopya eksik")).toBeVisible()
  })

  it('the run list leaves the replication verdict to the run page', () => {
    state.page = { items: [makeRun({ status: 'Succeeded', replication: healthOf('InsufficientReplicas', 1) })], totalCount: 1, page: 1, pageSize: 25 }
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><BackupsPage /></MemoryRouter></QueryClientProvider>)
    expect(screen.getAllByText('Başarılı').length).toBeGreaterThan(0)
    expect(screen.queryByText("2 kopya eksik")).not.toBeInTheDocument()
  })

  it('a pre-existing run without the field renders exactly as before', () => {
    state.run = makeRun({ status: 'Succeeded' })
    renderDetail()
    expect(screen.queryByRole('region', { name: "Kopyalar" })).not.toBeInTheDocument()
  })
})
