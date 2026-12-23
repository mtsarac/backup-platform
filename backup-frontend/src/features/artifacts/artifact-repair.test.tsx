import { fireEvent, screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import type { BackupArtifact, ReplicaRepairOperation, StartReplicaRepairRequest } from './types'
import { failureMessage } from '@/lib/api/failure-messages'
import { ArtifactDetail } from '@/pages/artifacts/artifact-detail-page'

const state = vi.hoisted(() => ({
  artifact: undefined as BackupArtifact | undefined,
  repairOp: undefined as ReplicaRepairOperation | undefined,
  startRepairFn: vi.fn(),
  cancelRepairFn: vi.fn(),
}))

vi.mock('@/features/tenancy/use-tenant', () => ({
  useTenant: () => ({ tenantId: 'tenant-1' }),
}))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: 'UserAdmin' } }) }))

vi.mock('@/features/artifacts/hooks', () => ({
  useArtifact: () => ({ data: state.artifact, isPending: false, error: null, refetch: vi.fn() }),
  useDeletionCheck: () => ({ check: { isSuccess: true, isFetching: false, error: null }, showRefusedWarning: vi.fn() }),
  isUnseenWarning: () => false,
  useArtifactActions: () => ({
    requestDelete: { isPending: false, error: null, mutate: vi.fn(), reset: vi.fn() },
    cancelDelete: { isPending: false, error: null, mutate: vi.fn(), reset: vi.fn() },
    abandonDelete: { isPending: false, error: null, mutate: vi.fn(), reset: vi.fn() },
    retryDelete: { isPending: false, error: null, mutate: vi.fn(), reset: vi.fn() },
  }),
  useReplicaRepair: () => ({
    startRepair: {
      isPending: false,
      error: null,
      mutate: (req: StartReplicaRepairRequest, opts?: { onSuccess?: (op: ReplicaRepairOperation) => void }) => {
        state.startRepairFn(req)
        opts?.onSuccess?.(state.repairOp ?? { id: 'repair-1', artifactId: 'artifact-1', storageConnectionId: 'sftp-conn', storageProvider: 'sftp', sourceReplicaId: 'rep-1', targetReplicaId: null, status: 'InProgress', failureCode: null, failureReason: null, transferredBytes: 0, totalBytes: 1048576, createdAt: '2026-10-11T12:00:00Z', startedAt: null, completedAt: null, cancellationRequestedAt: null, requestedByUserId: null, targetKey: null, attemptCount: 0, maxAttempts: 5, isExhausted: false })
      },
    },
    cancelRepair: {
      isPending: false,
      error: null,
      mutate: (id: string, opts?: { onSuccess?: () => void }) => {
        state.cancelRepairFn(id)
        opts?.onSuccess?.()
      },
    },
  }),
  useRepairStatus: () => ({
    data: state.repairOp,
    isPending: false,
    error: null,
  }),
  useArtifactRepairs: () => ({
    data: state.repairOp ? [state.repairOp] : [],
    isPending: false,
    error: null,
  }),
}))

const sampleArtifact = (destState = 'Failed', hasVerifiedReplica = true): BackupArtifact => ({
  id: 'artifact-1',
  backupType: 'Full',
  sizeBytes: 1048576,
  sourceChecksum: 'a'.repeat(64),
  artifactChecksum: 'b'.repeat(64),
  checksumAlgorithm: 'sha256',
  createdAt: '2026-10-11T12:00:00Z',
  state: 'Available',
  acceptedAt: '2026-10-11T12:00:00Z',
  retentionExpiresAt: new Date(Date.now() + 86400000).toISOString(),
  retentionPinnedAt: null,
  deleteAfter: null,
  deleteReason: null,
  cancelDeleteAllowed: false,
  jobName: 'Test Job',
  databaseName: 'TestDb',
  agentName: 'Test Agent',
  runId: 'run-1',
  jobId: 'job-1',
  attemptId: 'attempt-1',
  replicas: hasVerifiedReplica ? [
    {
      id: 'rep-1',
      storageProvider: 'central',
      storageConnectionId: 'central-conn',
      storageTarget: 'central',
      key: 'central/key',
      sizeBytes: 1048576,
      checksum: 'b'.repeat(64),
      checksumAlgorithm: 'sha256',
      verificationState: 'Verified',
      verificationMethod: 'ReadBack',
      createdAt: '2026-10-11T12:00:00Z',
      verifiedAt: '2026-10-11T12:00:00Z',
      status: 'Available',
      usable: true,
      deleteRequestedAt: null,
      deleteAfter: null,
      deleteReason: null,
      deletedAt: null,
      deleteAttempts: 0,
      deleteFailureCode: null,
      deleteNextAttemptAt: null,
      deletionExecutor: 'Backend',
      waitingForAgent: false,
    },
  ] : [],
  replication: {
    requiredVerifiedReplicas: 2,
    verifiedReplicas: 1,
    destinationCount: 2,
    status: 'Degraded',
    policySatisfied: false,
    destinations: [
      {
        storageProvider: 'central',
        storageConnectionId: 'central-conn',
        isPrimary: true,
        state: 'Verified',
        failureCode: null,
        failureReason: null,
        objectMayRemain: false,
        replicaId: 'rep-1',
        replicaStatus: 'Available',
      },
      {
        storageProvider: 'sftp',
        storageConnectionId: 'sftp-conn',
        isPrimary: false,
        state: destState,
        failureCode: destState === 'Failed' ? 'StorageUnavailable' : null,
        failureReason: destState === 'Failed' ? 'SFTP connection timed out.' : null,
        objectMayRemain: false,
        replicaId: null,
        replicaStatus: null,
      },
    ],
  },
})

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/tenants/tenant-1/artifacts/artifact-1']}>
        <Routes>
          <Route path="/tenants/:tenantId/artifacts/:id" element={<ArtifactDetail id="artifact-1" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

describe('Manual replica repair frontend flow', () => {
  beforeEach(() => {
    setFeatureFlags({ replicaRepair: true })
    state.artifact = undefined
    state.repairOp = undefined
    state.startRepairFn.mockClear()
    state.cancelRepairFn.mockClear()
  })

  const openDetails = () => fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
  it('keeps copy counts with replication while preserving destination outcome and stored replica lifecycle', () => {
    state.artifact = sampleArtifact('Failed', true)
    renderPage()
    const answers = within(screen.getByRole('region', { name: 'Kısaca durum' }))
    expect(answers.getByText('Sağlam')).toBeVisible()
    expect(answers.queryByText(/kopyanın bütünlüğü doğrulandı/)).not.toBeInTheDocument()
    openDetails()
    const replication = within(screen.getByRole('region', { name: 'Çoğaltma' }))
    expect(replication.getByText('1 / 2 doğrulanmış kopya gerekli · 2 hedef')).toBeVisible()
    expect(within(replication.getByRole('table', { name: 'Hedef sonuçları' })).getByText('Doğrulandı')).toBeVisible()
    expect(replication.getByRole('button', { name: 'Onar' })).toBeEnabled()
    const replicas = within(screen.getByRole('region', { name: /^Kopyalar/ }))
    expect(replicas.getByText('Evet · dosya korunuyor')).toBeVisible()
    expect(replicas.getByText('Doğrulama durumu').closest('div')).toHaveTextContent('Doğrulandı')
  })

  it('shows replication on a phone without repair or cancel buttons', () => {
    setViewport(false)
    state.artifact = sampleArtifact('Failed', true)
    state.repairOp = { id: 'repair-1', artifactId: 'artifact-1', storageConnectionId: 'sftp-conn', storageProvider: 'sftp', sourceReplicaId: 'rep-1', targetReplicaId: null, status: 'InProgress', failureCode: null, failureReason: null, transferredBytes: 0, totalBytes: 1048576, createdAt: '2026-10-11T12:00:00Z', startedAt: null, completedAt: null, cancellationRequestedAt: null, requestedByUserId: null, targetKey: null, attemptCount: 0, maxAttempts: 5, isExhausted: false }
    renderPage()
    openDetails()
    expect(within(screen.getByRole('region', { name: 'Çoğaltma' })).getByText('1 / 2 doğrulanmış kopya gerekli · 2 hedef')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Onar' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Onarımı iptal et' })).not.toBeInTheDocument()
  })

  it('offers no repair while the replicaRepair feature is off', () => {
    setFeatureFlags({})
    state.artifact = sampleArtifact('Failed', true)
    renderPage()
    openDetails()
    expect(screen.queryByRole('button', { name: 'Onar' })).not.toBeInTheDocument()
  })

  it('renders Repair button for failed destination when verified source exists', async () => {
    state.artifact = sampleArtifact('Failed', true)
    renderPage()
    openDetails()

    const repairButton = screen.getByRole('button', { name: /onar/i })
    expect(repairButton).toBeInTheDocument()
  })

  it('does not render Repair button for verified destination', async () => {
    state.artifact = sampleArtifact('Verified', true)
    renderPage()
    openDetails()

    expect(screen.queryByRole('button', { name: /^onar$/i })).not.toBeInTheDocument()
  })

  it('does not render Repair button when no verified source replica exists', async () => {
    state.artifact = sampleArtifact('Failed', false)
    renderPage()
    openDetails()

    expect(screen.queryByRole('button', { name: /^onar$/i })).not.toBeInTheDocument()
  })

  it('clicking Repair triggers start repair and renders in-progress state', async () => {
    state.artifact = sampleArtifact('Failed', true)
    state.repairOp = {
      id: 'repair-1',
      artifactId: 'artifact-1',
      storageConnectionId: 'sftp-conn',
      storageProvider: 'sftp',
      sourceReplicaId: 'rep-1',
      targetReplicaId: null,
      status: 'InProgress',
      failureCode: null,
      failureReason: null,
      transferredBytes: 524288,
      totalBytes: 1048576,
      createdAt: '2026-10-11T12:00:00Z',
      startedAt: '2026-10-11T12:00:01Z',
      completedAt: null,
      cancellationRequestedAt: null,
      requestedByUserId: null,
      targetKey: null,
      attemptCount: 0,
      maxAttempts: 5,
      isExhausted: false,
    }

    renderPage()
    openDetails()

    const user = userEvent.setup()
    const repairButton = screen.getByRole('button', { name: /^onar$/i })
    await user.click(repairButton)
    expect(state.startRepairFn).not.toHaveBeenCalled()
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Kaynak kopya korunur.')
    await user.click(screen.getByRole('button', { name: 'Onarımı başlat' }))

    expect(state.startRepairFn).toHaveBeenCalledWith({
      storageConnectionId: 'sftp-conn',
      storageProvider: 'sftp',
    })

    expect(screen.getByText(/Onarım işlemi devam ediyor/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Onarımı iptal et/i })).toBeInTheDocument()
  })

  it('renders auto-retry pending indicator with attempt count and next retry time', () => {
    state.artifact = sampleArtifact('Failed', true)
    state.repairOp = {
      id: 'repair-2',
      artifactId: 'artifact-1',
      storageConnectionId: 'sftp-conn',
      storageProvider: 'sftp',
      sourceReplicaId: 'rep-1',
      targetReplicaId: null,
      status: 'Pending',
      failureCode: 'StorageUnavailable',
      failureReason: 'Connection timed out',
      transferredBytes: 0,
      totalBytes: 1048576,
      createdAt: '2026-10-11T12:00:00Z',
      startedAt: '2026-10-11T12:00:01Z',
      completedAt: null,
      cancellationRequestedAt: null,
      requestedByUserId: null,
      targetKey: null,
      attemptCount: 2,
      maxAttempts: 5,
      nextRetryAt: '2026-10-11T12:05:00Z',
      lastFailureCode: 'StorageUnavailable',
      isExhausted: false,
    }

    renderPage()
    openDetails()

    expect(screen.getByText((_, element) => element?.tagName === 'P' && /Otomatik yeniden deneme bekleniyor \(Deneme 2 \/ 5\)/i.test(element.textContent ?? ''))).toBeInTheDocument()
    expect(screen.getAllByText(failureMessage('StorageUnavailable'), { exact: false }).length).toBeGreaterThanOrEqual(1)
    expect(screen.getByRole('button', { name: /^onar$/i })).toBeInTheDocument()
  })

  it('renders retry exhausted indicator when max attempts reached', () => {
    state.artifact = sampleArtifact('Failed', true)
    state.repairOp = {
      id: 'repair-3',
      artifactId: 'artifact-1',
      storageConnectionId: 'sftp-conn',
      storageProvider: 'sftp',
      sourceReplicaId: 'rep-1',
      targetReplicaId: null,
      status: 'Failed',
      failureCode: 'StorageUnavailable',
      failureReason: 'Connection timed out',
      transferredBytes: 0,
      totalBytes: 1048576,
      createdAt: '2026-10-11T12:00:00Z',
      startedAt: '2026-10-11T12:00:01Z',
      completedAt: '2026-10-11T12:30:00Z',
      cancellationRequestedAt: null,
      requestedByUserId: null,
      targetKey: null,
      attemptCount: 5,
      maxAttempts: 5,
      nextRetryAt: null,
      lastFailureCode: 'StorageUnavailable',
      isExhausted: true,
    }

    renderPage()
    openDetails()

    expect(screen.getByText((_, element) => element?.tagName === 'P' && /Yeniden deneme sınırına ulaşıldı \(5 \/ 5\)/i.test(element.textContent ?? ''))).toBeInTheDocument()
    expect(screen.getAllByText(failureMessage('StorageUnavailable'), { exact: false }).length).toBeGreaterThanOrEqual(1)
    expect(screen.getByText(/Son hata:|Last error:/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /^onar$/i })).toBeInTheDocument()
  })
})
