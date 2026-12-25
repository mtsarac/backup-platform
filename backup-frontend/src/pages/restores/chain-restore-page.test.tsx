import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen } from '@testing-library/react'
import axe from 'axe-core'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import type { BackupJob } from '@/features/backup-jobs/types'
import { setViewport } from '@/test/viewport'
import { ChainRestorePage } from './chain-restore-page'

const tenancy = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => tenancy }))
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJob: vi.fn().mockResolvedValue({ id: 'job-1' }) }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: [job], isPending: false, error: null }) }))
vi.mock('@/features/restores/hooks', () => ({
  useRestorePoints: () => ({ data: { paths: [{ chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1', kind: 'LogBacked', earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T14:35:00Z', latestIsConservative: false, memberCount: 2, brokenReason: null, members: [], points: [], excludedRanges: [], ranges: [{ earliestAt: '2026-11-10T06:00:00Z', latestAt: '2026-11-10T14:35:00Z' }] }], target: null, restoreOnlyByDownload: false }, isPending: false, isFetching: false, isError: false, error: null, refetch: vi.fn() }),
  useRestoreTargets: () => ({ data: undefined, isError: false }),
  useRestore: () => ({ data: undefined, error: null, isFetching: false }),
  useChainRestorePrecheck: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useStartChainRestore: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useStartRestoreDiscovery: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useStartRestorePrecheck: () => ({ mutateAsync: vi.fn(), isPending: false }),
}))

const job = {
  id: 'job-1', createdAt: '2026-10-01T08:00:00Z', name: 'ERP veritabanı', agentId: 'agent-a', agentName: 'SQL bilgisayarı',
  enabled: true, overlapPolicy: 'Skip', overlap: 'Skip',
  plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: '0 2 * * *', timeZone: 'Europe/Istanbul', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: null } }] },
  nextOccurrenceAt: null, lastRun: null, restoreOnlyByDownload: false, agentRevoked: false,
  configuration: { engine: 'mssql', host: 'sql.local', port: 1433, database: 'SalesDB', integratedSecurity: true, destinations: [], checksumPolicy: 'Preferred', compressionPolicy: 'Preferred', encryptionPolicy: 'Disabled' },
} as unknown as BackupJob

function mount() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter initialEntries={['/tenants/tenant-a/backup-jobs/job-1/restore']}>
    <Routes><Route path="/tenants/:tenantId/backup-jobs/:id/restore" element={<ChainRestorePage />} /></Routes>
  </MemoryRouter></QueryClientProvider>)
}
describe('chain restore page', () => {
  beforeEach(() => setViewport(true))

  it('shows the moment step on a desktop with no accessibility violations', async () => {
    const { container } = mount()
    expect(await screen.findByRole('heading', { name: 'Hangi ana?' })).toBeTruthy()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })

  it('shows only the wider-screen notice on a phone', () => {
    setViewport(false)
    mount()
    expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeTruthy()
    expect(screen.queryByRole('heading', { name: 'Hangi ana?' })).toBeNull()
  })
})
