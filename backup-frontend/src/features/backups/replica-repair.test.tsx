import { screen, waitFor, within } from '@testing-library/react'
import axe from 'axe-core'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { apiRequest, ApiError } from '@/lib/api/client'
import type * as ApiClient from '@/lib/api/client'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import type { BackupArtifact, ReplicaRepairOperation } from '@/features/artifacts/types'
import { BackupDetailPage } from '@/pages/backups/backup-detail-page'
import { makeRun } from './test-data'

vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof ApiClient>(), apiRequest: vi.fn() }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: 'UserAdmin' } }) }))
const state = vi.hoisted(() => ({ run: undefined as unknown }))
vi.mock('@/features/backups/hooks', () => ({
  useBackup: () => ({ data: state.run, isPending: false, error: null }),
  useBackupActions: () => ({
    retry: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    cancel: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    pause: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
    resume: { isPending: false, error: null, mutateAsync: vi.fn(), reset: vi.fn() },
  }),
}))

const destination = (storageProvider: string, destinationState: string, isPrimary = false) => ({
  storageProvider, storageConnectionId: `${storageProvider}-conn`, isPrimary, state: destinationState,
  failureCode: destinationState === 'Failed' ? 'StorageUnavailable' : null, failureReason: null, objectMayRemain: false,
  replicaId: null, replicaStatus: null,
})

function artifact(destinationState = 'Failed', verifiedSource = true, overrides: Partial<BackupArtifact> = {}): BackupArtifact {
  return {
    id: 'artifact-1', state: 'Available', backupType: 'Full', sizeBytes: 1024, artifactChecksum: 'abc', checksumAlgorithm: 'sha256',
    createdAt: '2026-10-11T12:00:00Z', retentionExpiresAt: '2099-01-01T00:00:00Z', retentionPinnedAt: null,
    replicas: [{ id: 'replica-1', verificationState: verifiedSource ? 'Verified' : 'Failed', status: 'Available', usable: verifiedSource }],
    replication: {
      requiredVerifiedReplicas: 2, verifiedReplicas: 1, destinationCount: 2, status: 'Degraded', policySatisfied: false,
      destinations: [destination('central', 'Verified', true), destination('sftp', destinationState)],
    },
    ...overrides,
  } as BackupArtifact
}

const repair = (overrides: Partial<ReplicaRepairOperation> = {}): ReplicaRepairOperation => ({
  id: 'repair-1', artifactId: 'artifact-1', storageConnectionId: 'sftp-conn', storageProvider: 'sftp', sourceReplicaId: 'replica-1', targetReplicaId: null,
  targetKey: null, status: 'InProgress', failureCode: null, failureReason: null, transferredBytes: 0, totalBytes: 1024, createdAt: '2026-10-11T12:00:00Z',
  startedAt: null, completedAt: null, cancellationRequestedAt: null, requestedByUserId: null, attemptCount: 1, maxAttempts: 5, isExhausted: false, ...overrides,
})

const request = vi.mocked(apiRequest)
let repairs: ReplicaRepairOperation[] = []
let start: () => ReplicaRepairOperation = () => repair({ status: 'Pending', attemptCount: 0 })

function serve(current: BackupArtifact) {
  const base = makeRun()
  state.run = { ...base, status: 'Succeeded', replication: current.replication, attempts: [{ ...base.attempts[0]!, artifacts: [current] }] }
  request.mockImplementation(async (path, options) => {
    if (path.endsWith('/repairs') && options?.method === 'POST') {
      const created = start()
      repairs = [created]
      return created
    }
    if (path.endsWith('/cancel')) {
      repairs = [repair({ status: 'Cancelled' })]
      return repairs[0]
    }
    if (path.endsWith('/repairs')) return repairs
    if (path.endsWith('/storage-connections')) return { items: [{ id: 'central-conn', name: 'Merkez arşiv' }, { id: 'sftp-conn', name: 'Ankara sunucusu' }] }
    return { items: [], page: 1, pageSize: 10, totalCount: 0 }
  })
}

async function openCopies() {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
    <MemoryRouter initialEntries={['/tenants/tenant-a/backup-runs/run-id']}><Routes><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>
  </QueryClientProvider>)
  const user = userEvent.setup()
  await user.click(screen.getByRole('tab', { name: 'Kopyalar' }))
  await screen.findByRole('region', { name: 'Kopyalar' })
  return user
}

const repairButton = () => screen.queryByRole('button', { name: /^Onar - / })
const posted = () => request.mock.calls.filter(([, options]) => options?.method === 'POST')

beforeEach(() => {
  setFeatureFlags({ replicaRepair: true })
  request.mockReset()
  repairs = []
  start = () => repair({ status: 'Pending', attemptCount: 0 })
})

describe('repair of a copy on the backup page', () => {
  it('offers the repair for a broken copy, explains it and starts it after confirmation', async () => {
    serve(artifact())
    const user = await openCopies()
    await user.click(await screen.findByRole('button', { name: /^Onar - / }))
    const dialog = screen.getByRole('alertdialog')
    expect(dialog).toHaveTextContent('Kaynak kopya korunur.')
    expect(posted()).toHaveLength(0)

    await user.click(within(dialog).getByRole('button', { name: 'Onarımı başlat' }))

    expect(await screen.findByText('Onarım sırada bekliyor')).toBeVisible()
    expect(posted()[0]).toEqual(['tenants/tenant-a/backup-artifacts/artifact-1/repairs', { method: 'POST', json: { storageConnectionId: 'sftp-conn', storageProvider: 'sftp' } }])
    expect(repairButton()).not.toBeInTheDocument()
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  it('shows a repair nobody on this page started and cancels it', async () => {
    repairs = [repair({ transferredBytes: 2 * 1024 * 1024 })]
    serve(artifact())
    const user = await openCopies()
    expect(await screen.findByText(/Sağlam kopyadan aktarılıyor ve doğrulanıyor/)).toHaveTextContent('2,1 MB aktarıldı')
    expect(repairButton()).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: /^Onarımı iptal et - / }))

    expect(await screen.findByText('Onarım işlemi iptal edildi.')).toBeVisible()
    expect(posted()[0]![0]).toBe('tenants/tenant-a/backup-artifacts/artifact-1/repairs/repair-1/cancel')
    expect(repairButton()).toBeInTheDocument()
  })

  it.each([
    ['quota_exceeded', 'Bu kopya depolama kotasında kalan alana sığmıyor; onarım başlatılmadı. Mevcut kopyalar silinmedi.'],
    ['subscription_required', 'Etkin bir abonelik bulunmadığı için onarım başlatılamadı.'],
    ['repair_already_in_progress', 'Bu hedef için devam eden bir onarım işlemi zaten var.'],
  ])('says why the server refused with %s', async (code, message) => {
    start = () => { throw new ApiError(422, { error: code }) }
    serve(artifact())
    const user = await openCopies()
    await user.click(await screen.findByRole('button', { name: /^Onar - / }))
    await user.click(screen.getByRole('button', { name: 'Onarımı başlat' }))

    await waitFor(() => expect(screen.getByRole('alertdialog')).toHaveTextContent(message))
    expect(screen.getByRole('alertdialog')).not.toHaveTextContent(code)
  })

  it('names the reason of a failed repair and offers another one', async () => {
    repairs = [repair({ status: 'Failed', failureCode: 'subscription_required' })]
    serve(artifact())
    await openCopies()
    expect(await screen.findByText('Son onarım başarısız: Etkin bir abonelik bulunmadığı için onarım başlatılamadı.')).toBeVisible()
    expect(repairButton()).toBeInTheDocument()
  })

  it('offers the repair of an expired backup, because the server decides whether it is the newest', async () => {
    serve(artifact('Failed', true, { retentionExpiresAt: '2020-01-01T00:00:00Z' }))
    await openCopies()
    expect(await screen.findByRole('button', { name: /^Onar - / })).toBeInTheDocument()
  })

  it.each([
    ['the copy is verified', artifact('Verified'), true],
    ['there is no verified source', artifact('Failed', false), true],
    ['the backup is deleted', artifact('Failed', true, { state: 'Deleted' }), true],
    ['the feature is off', artifact(), false],
  ])('offers no repair when %s', async (_reason, current, enabled) => {
    setFeatureFlags({ replicaRepair: enabled })
    serve(current)
    await openCopies()
    expect(repairButton()).not.toBeInTheDocument()
  })

  it('is view-only below 1024 px while a running repair stays visible', async () => {
    setViewport(false)
    repairs = [repair()]
    serve(artifact())
    await openCopies()
    expect(await screen.findByText(/Sağlam kopyadan aktarılıyor/)).toBeVisible()
    for (const name of [/^Onar - /, /^Onarımı iptal et - /]) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
    expect(posted()).toHaveLength(0)
  })

  it('tells copies apart by the connection name and says how many are missing', async () => {
    serve(artifact())
    await openCopies()
    const table = screen.getByRole('table', { name: 'Hedef sonuçları' })
    expect(await within(table).findByText('Ankara sunucusu')).toBeVisible()
    expect(within(table).getByText('Merkez arşiv')).toBeVisible()
    expect(screen.getByText('1 kopya eksik')).toBeVisible()
    expect(screen.getByText('1 sağlam kopya var, 2 gerekli')).toBeVisible()
  })

  it('shows a running repair as the state of the copy instead of the old failure', async () => {
    repairs = [repair()]
    serve(artifact())
    await openCopies()
    const table = screen.getByRole('table', { name: 'Hedef sonuçları' })
    expect(await within(table).findByText('Onarılıyor')).toBeVisible()
    expect(within(table).queryByText('Başarısız')).not.toBeInTheDocument()
    expect(within(table).queryByText('Depolama geçici olarak kullanılamıyor.')).not.toBeInTheDocument()
  })

  it('moves the focus to the new button when the pressed one disappears', async () => {
    serve(artifact())
    const user = await openCopies()
    await user.click(await screen.findByRole('button', { name: /^Onar - / }))
    await user.click(screen.getByRole('button', { name: 'Onarımı başlat' }))
    const cancel = await screen.findByRole('button', { name: /^Onarımı iptal et - / })
    await waitFor(() => expect(cancel).toHaveFocus())

    await user.click(cancel)

    await waitFor(() => expect(screen.getByRole('button', { name: /^Onar - / })).toHaveFocus())
  })

  it('has no detectable accessibility violations', async () => {
    serve(artifact())
    await openCopies()
    await screen.findByRole('button', { name: /^Onar - / })
    expect((await axe.run(document.body, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
  })
})
