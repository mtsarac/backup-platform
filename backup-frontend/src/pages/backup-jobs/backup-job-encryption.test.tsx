import { fireEvent, screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, MemoryRouter, Route, RouterProvider } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { BackupJobWizardPage } from './backup-job-wizard-page'
import { BackupJobList } from '@/features/backup-jobs/backup-job-list'
import { getBackupJobs, saveBackupJob } from '@/features/backup-jobs/api'
import type { BackupJob } from '@/features/backup-jobs/types'
import { ApiError } from '@/lib/api/client'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/agents/api', () => ({ getAgents: vi.fn().mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL Agent', operationalStatus: 'Online' }]) }))
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/backup-jobs/api', () => ({ saveBackupJob: vi.fn(), getBackupJobs: vi.fn(), startJobRun: vi.fn(), getHealthTimeline: vi.fn().mockResolvedValue({ jobs: [] }) }))
vi.mock('@/features/backups/api', () => ({ getBackups: vi.fn().mockResolvedValue({ items: [], totalCount: 1, page: 1, pageSize: 1 }), getBackup: vi.fn() }))
vi.mock('@/features/dashboard/api', () => ({ getHealthSummary: vi.fn().mockResolvedValue({ totalJobs: 0, state: null, jobs: [] }) }))

const job: BackupJob = {
  id: 'job-a', createdAt: '2026-10-01T08:00:00Z', name: 'ERP backup', agentId: 'agent-a', agentName: 'SQL Agent', enabled: true, overlapPolicy: 'Skip', plan: null, nextOccurrenceAt: null, lastRun: null, restoreOnlyByDownload: false, olderBackupsKept: false, agentRevoked: false,
  configuration: { engine: 'mssql', database: 'ERP', host: 'sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false, stagingReference: 'default', storagePrefix: '', destinations: [{ storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true }], requiredVerifiedReplicaCount: 1, copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off' },
  retryPolicy: { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 300, backoff: 'Exponential', jitter: 0.2 },
  retention: { enabled: true, keepForSeconds: 1209600, deleteGracePeriodSeconds: 86400 },
}
const withPolicy = (encryptionPolicy: BackupJob['configuration']['encryptionPolicy']): BackupJob => ({ ...job, configuration: { ...job.configuration, encryptionPolicy } })

function renderWizard(route = '/tenants/tenant-a/backup-jobs/new') {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const router = createMemoryRouter(createRoutesFromElements(<>
    <Route path="/tenants/:tenantId/backup-jobs/new" element={<BackupJobWizardPage />} />
  </>), { initialEntries: [route] })
  return render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>)
}
const next = (times = 1) => { for (let i = 0; i < times; i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' })) }
beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
})
async function reachOptionsStep() {
  fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
  fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
  fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'ERP backup' } })
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
  fireEvent.change(screen.getByLabelText('SQL Server ana bilgisayarı / veritabanı sunucusu'), { target: { value: 'sql' } })
  fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'ERP' } })
  next(2)
  fireEvent.click(screen.getByRole('tab', { name: 'Saklama ve koruma' }))
  await screen.findByRole('switch', { name: /^Şifreleme:/ })
}

describe('encryption switch in the job wizard', () => {
  it('starts on ("Açık") and sends Required untouched', async () => {
    renderWizard()
    await reachOptionsStep()
    expect(screen.getByRole('switch', { name: 'Şifreleme: Açık' })).toBeChecked()
    expect(screen.queryByRole('combobox', { name: 'Yedek şifreleme politikası' })).not.toBeInTheDocument()
    next()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration.encryptionPolicy).toBe('Required')
  })

  it('turning it off sends Off, drops the recovery key link and shows "Kapalı" in the summary', async () => {
    renderWizard()
    await reachOptionsStep()
    expect(screen.getByRole('link', { name: 'Kurtarma anahtarı' })).toHaveAttribute('href', '/tenants/tenant-a/settings/recovery-key')
    fireEvent.click(screen.getByRole('switch', { name: 'Şifreleme: Açık' }))
    expect(screen.getByRole('switch', { name: 'Şifreleme: Kapalı' })).not.toBeChecked()
    expect(screen.queryByRole('link', { name: 'Kurtarma anahtarı' })).not.toBeInTheDocument()
    next()
    expect(screen.getByText('Kapalı')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration.encryptionPolicy).toBe('Off')
  })
})

describe('encryption policy on the job list', () => {
  it('leaves the policy off the list', async () => {
    vi.mocked(getBackupJobs).mockResolvedValue([job, { ...withPolicy('Required'), id: 'job-b', name: 'Billing backup' }])
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><MemoryRouter><BackupJobList /></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByText('Billing backup')).toBeInTheDocument()
    expect(screen.queryByText(/Gerekli/)).not.toBeInTheDocument()
  })
})
