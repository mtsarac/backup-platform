import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { setViewport } from '@/test/viewport'
import { render } from '@/test/render'
import { ApiError } from '@/lib/api/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { BackupArtifact } from '@/features/artifacts/types'
import { RestoresPage } from '@/pages/restores/restores-page'
import { RestoreDetailPage } from '@/pages/restores/restore-detail-page'
import { BackupCenterLayout } from '@/pages/backup-center/backup-center-layout'
import { RestoreWizardPage } from '@/pages/restores/restore-wizard-page'
import * as RestoreApi from './api'
import * as AgentApi from '@/features/agents/api'
import * as ArtifactApi from '@/features/artifacts/api'
import * as BackupApi from '@/features/backups/api'
import * as BackupJobApi from '@/features/backup-jobs/api'
import { makeRun } from '@/features/backups/test-data'
import type { RestorePage, RestoreResult, RestoreTargetsResponse, RestoreView } from './types'
import { LocationProbe } from '@/features/platform/location-probe'
import { PrecheckResults } from './precheck-results'
import { changeLanguage } from '@/lib/i18n/runtime'
import { describeFailure } from '@/lib/api/failure-messages'

const tenancy = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => tenancy }))

vi.mock('./api', () => ({
  getRestores: vi.fn(),
  getRestore: vi.fn(),
  getRestoreTargets: vi.fn(),
  startRestore: vi.fn(),
  startRestorePrecheck: vi.fn(),
  startRestoreDiscovery: vi.fn(),
  cancelRestore: vi.fn(),
  storeDatabaseLogin: vi.fn(),
}))

vi.mock('@/features/file-browsing/hooks', () => ({
  useFileBrowse: vi.fn(() => ({ isPending: false, error: null, refetch: vi.fn(), data: {
    status: 'completed',
    entries: [
      { name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true },
      { name: 'Muhasebe', relativePath: 'Muhasebe', isDirectory: true },
      { name: 'diger', relativePath: 'diger', isDirectory: true },
    ],
  } })),
}))

vi.mock('@/features/agents/api', () => ({
  getAgents: vi.fn(),
}))

vi.mock('@/features/backups/api', async (importOriginal) => ({ ...await importOriginal<typeof BackupApi>(), getBackup: vi.fn() }))
vi.mock('@/features/artifacts/api', () => ({
  getArtifact: vi.fn(),
  listArtifacts: vi.fn(),
  listBackupFiles: vi.fn(),
  prepareSelectionDownload: vi.fn(),
  getDownloadStatus: vi.fn(),
}))
vi.mock('@/features/backup-jobs/api', () => ({
  getBackupJob: vi.fn(),
}))

const sampleArtifact: BackupArtifact = {
  id: 'artifact-1',
  backupType: 'Full',
  databaseName: 'SalesDB',
  state: 'Available',
  sizeBytes: 850000,
  sourceChecksum: 'sha256-test-checksum',
  artifactChecksum: 'sha256-test-checksum',
  checksumAlgorithm: 'sha256',
  createdAt: '2026-10-08T12:00:00Z',
  acceptedAt: '2026-10-08T12:00:00Z',
  retentionExpiresAt: null,
  retentionPinnedAt: null,
  deleteAfter: null,
  deleteReason: null,
  runId: 'run-1',
  jobId: 'job-1',
  attemptId: 'attempt-1',
  cancelDeleteAllowed: true,
  replicas: [
    {
      id: 'replica-1',
      storageProvider: 'central',
      storageConnectionId: 'connection-central',
      storageTarget: 'default',
      key: 'test-key',
      status: 'Available',
      verificationState: 'Verified',
      verificationMethod: 'Checksum',
      usable: true,
      verifiedAt: '2026-10-08T12:01:00Z',
      sizeBytes: 850000,
      checksum: 'sha256-test-checksum',
      checksumAlgorithm: 'sha256',
      deleteAttempts: 0,
      deleteRequestedAt: null,
      deleteAfter: null,
      deleteReason: null,
      deletedAt: null,
      deleteFailureCode: null,
      deleteNextAttemptAt: null,
      deletionExecutor: 'Backend',
      waitingForAgent: false,
      createdAt: '2026-10-08T12:00:00Z',
    },
  ],
}

const hrArtifact: BackupArtifact = { ...sampleArtifact, id: 'artifact-2', databaseName: 'HRDB', jobName: 'Nightly HR' }

const sampleTargets: RestoreTargetsResponse = {
  artifactId: 'artifact-1',
  engine: 'mssql',
  sourceDatabase: 'SalesDB',
  backupType: 'Full',
  sizeBytes: 850000,
  agents: [
    {
      agentId: 'agent-1',
      hostName: 'SQL Server Agent 1',
      status: 'Active',
      connectivity: 'online',
      canRestore: true,
      canPrecheck: true,
      canDiscover: true,
      canVerify: false,
      sourceEligible: true,
      sourceAccess: 'CentralStorage',
      rejectionCode: null,
      rejectionMessage: null,
      readyRestoreRelativeDirectory: '@ready-restore',
      readyRestorePath: '/var/lib/backup-platform-agent/restored',
    },
    {
      agentId: 'agent-2',
      hostName: 'Offline Agent 2',
      status: 'Active',
      connectivity: 'offline',
      canRestore: false,
      canPrecheck: false,
      canDiscover: false,
      canVerify: false,
      sourceEligible: false,
      sourceAccess: null,
      rejectionCode: 'agent_transfer_required',
      rejectionMessage: 'Replica başka bir Agent üzerinde.',
    },
  ],
  targets: [
    {
      jobId: 'job-1',
      jobName: 'Nightly Sales Backup',
      agentId: 'agent-1',
      database: 'SalesDB',
      target: {
        host: 'localhost',
        port: 1433,
        integratedSecurity: true,
        databaseCredentialReference: 'sql_smoke',
        encrypt: true,
        trustServerCertificate: true,
      },
    },
  ],
}

const sampleRestore: RestoreView = {
  id: 'restore-1',
  artifactId: 'artifact-1',
  replicaId: 'replica-1',
  agentId: 'agent-1',
  databaseName: 'RestoredSalesDB',
  status: 'Running',
  mode: 'NewDatabase',
  overwritePolicy: 'Forbidden',
  sourceAccess: 'CentralStorage',
  purpose: 'Execution',
  target: {
    host: 'localhost',
    port: 1433,
    integratedSecurity: true,
    databaseCredentialReference: 'sql_smoke',
    encrypt: true,
    trustServerCertificate: true,
  },
  options: {
    terminateActiveConnections: false,
    verifyChecksum: true,
    verifyBackup: true,
  },
  createdAt: '2026-10-08T12:10:00Z',
  startedAt: '2026-10-08T12:10:05Z',
  completedAt: null,
  cancellationRequestedAt: null,
  failureCode: null,
  reason: null,
  targetState: null,
  targetStateSummary: null,
  progress: { stage: 'Restoring', percent: 65.5, at: '2026-10-08T12:11:00Z' },
  replicaPinned: true,
  result: null,
  attempts: [
    {
      id: 'attempt-1',
      number: 1,
      status: 'Running',
      createdAt: '2026-10-08T12:10:00Z',
      leasedAt: '2026-10-08T12:10:02Z',
      startedAt: '2026-10-08T12:10:05Z',
      completedAt: null,
      failureCode: null,
      reason: null,
      targetState: null,
      progressStage: 'Restoring',
      progressPercent: 65.5,
      progressAt: '2026-10-08T12:11:00Z',
    },
  ],
}

const sampleRestorePage: RestorePage = {
  items: [sampleRestore],
  totalCount: 1,
  page: 1,
  pageSize: 25,
}

function renderWithClient(ui: React.ReactElement, initialRoute = '/') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[initialRoute]}>
        {ui}
      </MemoryRouter>
    </QueryClientProvider>
  )
}

const listRestores = (page: RestorePage) => vi.mocked(RestoreApi.getRestores).mockResolvedValue(page)

beforeEach(() => {
  tenancy.tenantId = 'tenant-a'

  listRestores(sampleRestorePage)
  vi.mocked(RestoreApi.getRestore).mockResolvedValue(sampleRestore)
  vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue(sampleTargets)
  vi.mocked(AgentApi.getAgents).mockResolvedValue([
    {
      agentId: 'agent-1',
      hostName: 'SQL Server Agent 1',
      status: 'Active',
      connectivity: 'online',
      operationalStatus: 'Online',
      lastSeenAt: null,
      lastHeartbeatAt: null,
      lastConnectedAt: null,
      platform: 'Linux',
      agentVersion: '1.0',
      protocolVersion: '1.0',
      capabilityRevision: null,
      osDescription: null,
      runtimeVersion: null,
      enrolledAt: null,
      capabilitiesRevision: null,
      capabilitiesReportedAt: null,
      capabilities: [],
    },
  ])
  vi.mocked(ArtifactApi.getArtifact).mockResolvedValue(sampleArtifact)
  vi.mocked(ArtifactApi.listArtifacts).mockResolvedValue({ items: [sampleArtifact, hrArtifact], totalCount: 2, page: 1, pageSize: 100 })
  vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({ id: 'run-1', status: 'Succeeded', attempts: [{ ...makeRun().attempts[0]!, artifacts: [sampleArtifact] }] }))
  vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(sampleRestore)
  vi.mocked(RestoreApi.startRestore).mockResolvedValue(sampleRestore)
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

const technicalRegions = () => screen.queryAllByRole('region', { name: 'Teknik ayrıntılar' })
async function closeTechnical() {
  for (const trigger of screen.queryAllByRole('button', { name: 'Teknik ayrıntılar', expanded: true })) await userEvent.click(trigger)
  expect(technicalRegions()).toHaveLength(0)
}
async function technicalWith(text: string | RegExp) {
  const count = screen.getAllByRole('button', { name: 'Teknik ayrıntılar' }).length
  for (let i = 0; i < count; i++) {
    await userEvent.click(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' })[i]!)
    const region = technicalRegions().find(node => typeof text === 'string' ? node.textContent?.includes(text) : text.test(node.textContent ?? ''))
    if (region) return within(region)
    await closeTechnical()
  }
  throw new Error(`No technical details contain ${String(text)}`)
}

describe('RestoresPage', () => {
  it('renders restore history list and filters', async () => {
    renderWithClient(<RestoresPage />)
    expect(await screen.findByText('RestoredSalesDB')).toBeInTheDocument()
    expect(screen.getByText("Yeni veritabanı")).toBeInTheDocument()
    expect(screen.getAllByText('Çalışıyor').length).toBeGreaterThan(0)
  })

  it('sends URL search, sorting and paging in one all-purpose request', async () => {
    listRestores({ ...sampleRestorePage, totalCount: 75 })
    renderWithClient(<RestoresPage />, '/?search=sales&status=Failed&sort=target&dir=asc&page=2')
    await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ purpose: 'All', search: 'sales', status: 'Failed', sort: 'target', dir: 'asc', page: 2, pageSize: 25 }), expect.anything()))
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('sales')
    fireEvent.click(await screen.findByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ page: 3 }), expect.anything()))
  })

  it('keeps focus on a sorted header button while the sorted restores load', async () => {
    renderWithClient(<RestoresPage />)
    await screen.findByText('RestoredSalesDB')
    const button = within(screen.getByRole('columnheader', { name: 'Hedef' })).getByRole('button')
    let release: () => void = () => undefined
    vi.mocked(RestoreApi.getRestores).mockImplementationOnce(() => new Promise(resolve => { release = () => resolve(sampleRestorePage) }))
    button.focus()
    await userEvent.keyboard('{Enter}')
    await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenCalledTimes(2))
    expect(button).toBeInTheDocument()
    expect(document.activeElement).toBe(button)
    release()
    await waitFor(() => expect(screen.getByRole('columnheader', { name: 'Hedef' })).toHaveAttribute('aria-sort', 'ascending'))
    expect(document.activeElement).toBe(button)
  })

  it('falls back to the last page when the URL asks for one past it, and never says there are no restores', async () => {
    vi.mocked(RestoreApi.getRestores).mockImplementation(async (_tenant, filters) => (filters?.page ?? 1) > 1 ? { items: [], totalCount: 3, page: filters?.page ?? 1, pageSize: 25 } : { ...sampleRestorePage, totalCount: 3 })
    renderWithClient(<><RestoresPage /><LocationProbe /></>, '/?page=5')
    expect(await screen.findByText('RestoredSalesDB')).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
    expect(screen.getByText('1-3 / 3 kayıt')).toBeInTheDocument()
    expect(screen.queryByText(/Henüz geri yükleme yapılmadı/)).not.toBeInTheDocument()
  })

  it('never shows or asks for a raw backup file id', async () => {
    renderWithClient(<RestoresPage />)
    await screen.findByText('RestoredSalesDB')
    expect(screen.queryByText('artifact-1')).not.toBeInTheDocument()
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument()
    expect(screen.queryByLabelText(/ID/)).not.toBeInTheDocument()
  })

  it('filters by a backup found through the picker by its name', async () => {
    renderWithClient(<RestoresPage />)
    await screen.findByText('RestoredSalesDB')
    await userEvent.type(screen.getByRole('combobox', { name: 'Yedek dosyası' }), 'hr')
    expect(within(screen.getByRole('listbox')).getAllByRole('option')).toHaveLength(1)
    await userEvent.click(screen.getByRole('option', { name: /HRDB/ }))
    await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ artifactId: 'artifact-2' }), expect.anything()))
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveDisplayValue(/HRDB/)
  })

  it('filters by computer name while preserving the selected backup and status', async () => {
    renderWithClient(<RestoresPage />, '/?artifactId=artifact-2&status=Failed')
    await screen.findByText('RestoredSalesDB')
    await userEvent.type(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' }), 'SQL')
    await userEvent.click(await screen.findByRole('option', { name: 'SQL Server Agent 1' }))
    await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ agentId: 'agent-1', artifactId: 'artifact-2', status: 'Failed' }), expect.anything()))
  })

  it('names the filtered backup even when it is older than the ones the picker loaded', async () => {
    vi.mocked(ArtifactApi.getArtifact).mockResolvedValue({ ...sampleArtifact, id: 'artifact-9', databaseName: 'OldDB' })
    renderWithClient(<RestoresPage />, '/?artifactId=artifact-9')
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveDisplayValue(/OldDB/))
    expect(RestoreApi.getRestores).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ artifactId: 'artifact-9' }), expect.anything())
  })

  it('shows plain text, not a dead link, while the backup run is unknown', async () => {
    vi.mocked(ArtifactApi.getArtifact).mockResolvedValue({ ...sampleArtifact, runId: null })
    listRestores({ ...sampleRestorePage, items: [{ ...sampleRestore }] })
    renderWithClient(<RestoresPage />)
    expect(await screen.findByText(/^SalesDB/)).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: /^SalesDB/ })).not.toBeInTheDocument()
  })

  it('names the source backup and the backup computer instead of showing ids', async () => {
    listRestores({ ...sampleRestorePage, items: [{ ...sampleRestore }] })
    renderWithClient(<RestoresPage />)
    expect(await screen.findByRole('link', { name: /^SalesDB/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    expect(within(screen.getByRole('table')).getByText('SQL Server Agent 1')).toBeInTheDocument()
  })

  it('titles a verification trial by the backup\'s database, tells the sources apart by date, and explains the untouched target', async () => {
    const unnamed = { ...sampleArtifact, databaseName: null }
    vi.mocked(ArtifactApi.getArtifact).mockResolvedValue(unnamed)
    vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({ id: 'run-1', status: 'Succeeded', attempts: [{ ...makeRun().attempts[0]!, artifacts: [unnamed] }] }))
    vi.mocked(RestoreApi.getRestores).mockResolvedValue({ ...sampleRestorePage, items: [{ ...sampleRestore, id: 'trial-1', purpose: 'Verification', databaseName: 'bp_verify_a042480e4a9c408f96a1852a850514fc', status: 'Succeeded', targetState: 'NotModified' }] })
    renderWithClient(<RestoresPage />)
    expect(await screen.findByRole('link', { name: 'Doğrulama denemesi: Uygulama' })).toHaveAttribute('href', '/tenants/tenant-a/restores/trial-1')
    expect(screen.queryByText(/bp_verify_/)).not.toBeInTheDocument()
    expect(await screen.findByRole('link', { name: /^Uygulama · .*2026/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    expect(screen.getByText('Hedef veritabanı değiştirilmedi')).toBeInTheDocument()
    expect(screen.queryByText('Değiştirilmedi')).not.toBeInTheDocument()
  })

  it('names a verification trial on its page and keeps the temporary database name in the technical details', async () => {
    const trial: RestoreView = { ...sampleRestore, purpose: 'Verification', databaseName: 'bp_verify_abc' }
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(trial)
    renderWithClient(<Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>, '/tenants/tenant-a/restores/restore-1')
    expect(await screen.findByRole('heading', { level: 1, name: 'Doğrulama denemesi: SalesDB' })).toBeInTheDocument()
    expect(screen.queryByText('bp_verify_abc')).not.toBeInTheDocument()
    expect((await technicalWith('bp_verify_abc')).getByText('bp_verify_abc')).toBeInTheDocument()
  })

  describe('when there is nothing to list', () => {
    beforeEach(() => listRestores({ items: [], totalCount: 0, page: 1, pageSize: 25 }))

    it('says why it is empty and offers one way forward: opening the backups to restore one', async () => {
      renderWithClient(<RestoresPage />)
      expect(await screen.findByText('Henüz geri yükleme yapılmadı. Bir yedeğin ayrıntısından geri yükleyebilirsiniz.')).toBeInTheDocument()
      const action = screen.getByRole('link', { name: 'Yedek dosyalarını aç' })
      expect(action).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
    })

    it('clears an empty filtered history from the filters and then offers the backup files', async () => {
      renderWithClient(<RestoresPage />, '/?status=Failed')
      await screen.findByText('Bu filtrelere uyan geri yükleme yok.')
      fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
      await waitFor(() => expect(RestoreApi.getRestores).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ purpose: 'All', page: 1 }), expect.anything()))
      expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
      expect(await screen.findByRole('link', { name: 'Yedek dosyalarını aç' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
    })
  })
})

describe('RestoresPage search, sorting and paging', () => {
  const lastQuery = () => vi.mocked(RestoreApi.getRestores).mock.lastCall?.[1]
  const location = () => screen.getByTestId('location')
  const header = (name: string) => screen.findByRole('columnheader', { name })
  const mountAt = async (url: string) => {
    renderWithClient(<><RestoresPage /><LocationProbe /></>, url)
    await screen.findByText('RestoredSalesDB')
  }

  it('asks for the newest restores first without sending a sort, and marks the time column as the sorted one', async () => {
    await mountAt('/')
    expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All' })
    expect(await header('Ne zaman')).toHaveAttribute('aria-sort', 'descending')
    for (const name of ['Hedef', 'Durum', 'Kaynak yedek', 'Yedekleme bilgisayarı']) expect(await header(name)).toHaveAttribute('aria-sort', 'none')
  })

  it.each([
    ['Hedef', 'target', 'asc'],
    ['Durum', 'status', 'asc'],
    ['Kaynak yedek', 'source', 'asc'],
    ['Yedekleme bilgisayarı', 'computer', 'asc'],
  ])('the %s header sorts by %s, %s first, and the next click reverses it', async (name, field, first) => {
    listRestores({ ...sampleRestorePage, totalCount: 75 })
    await mountAt('/?page=2')
    fireEvent.click(within(await header(name)).getByRole('button'))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All', sort: field, dir: first }))
    expect(await header(name)).toHaveAttribute('aria-sort', 'ascending')
    expect(location()).toHaveTextContent(`/?sort=${field}&dir=${first}`)
    fireEvent.click(within(await header(name)).getByRole('button'))
    await waitFor(() => expect(lastQuery()).toMatchObject({ sort: field, dir: 'desc' }))
    expect(await header(name)).toHaveAttribute('aria-sort', 'descending')
  })

  it('returning to the default order drops the sort from the request and the URL', async () => {
    await mountAt('/?sort=createdAt&dir=asc')
    expect(lastQuery()).toMatchObject({ sort: 'createdAt', dir: 'asc' })
    fireEvent.click(within(await header('Ne zaman')).getByRole('button'))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All' }))
    expect(location()).toHaveTextContent(/^\/$/)
  })

  it('searches the restores, keeps the filters and goes back to the first page', async () => {
    listRestores({ ...sampleRestorePage, totalCount: 75 })
    await mountAt('/?status=Failed&page=2')
    fireEvent.change(screen.getByRole('searchbox', { name: 'Ara' }), { target: { value: '  satış  ' } })
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All', status: 'Failed', search: 'satış' }))
    expect(location()).toHaveTextContent(/^\/\?status=Failed&search=\+\+sat%C4%B1%C5%9F\+\+$/)
  })

  it('restores the search, the sort and the page from the URL and ignores an unknown sort', async () => {
    listRestores({ ...sampleRestorePage, totalCount: 75 })
    await mountAt('/?search=sales&sort=computer&dir=desc&page=3')
    expect(lastQuery()).toEqual({ page: 3, pageSize: 25, purpose: 'All', search: 'sales', sort: 'computer', dir: 'desc' })
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('sales')
    expect(await header('Yedekleme bilgisayarı')).toHaveAttribute('aria-sort', 'descending')
    cleanup()
    listRestores(sampleRestorePage)
    await mountAt('/?sort=databaseName&dir=sideways')
    expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All' })
  })

  it('pages with the search and sort in place, and a new sort goes back to page 1', async () => {
    listRestores({ ...sampleRestorePage, totalCount: 75 })
    await mountAt('/?search=sales&sort=status&dir=asc')
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 2, pageSize: 25, purpose: 'All', search: 'sales', sort: 'status', dir: 'asc' }))
    expect(location()).toHaveTextContent('search=sales&sort=status&dir=asc&page=2')
    fireEvent.click(within(await header('Kaynak yedek')).getByRole('button'))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All', search: 'sales', sort: 'source', dir: 'asc' }))
  })

  it('says nothing matched the search and clears it, keeping the sort', async () => {
    listRestores({ items: [], totalCount: 0, page: 1, pageSize: 25 })
    renderWithClient(<><RestoresPage /><LocationProbe /></>, '/?search=yok&sort=target&dir=asc')
    expect(await screen.findByText('Bu filtrelere uyan geri yükleme yok.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 25, purpose: 'All', sort: 'target', dir: 'asc' }))
    expect(location()).toHaveTextContent(/^\/\?sort=target&dir=asc$/)
  })
})

describe('RestoreDetailPage', () => {
  it('renders running restore progress and allows cancellation for operators', async () => {
    renderWithClient(
      <Routes>
        <Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} />
      </Routes>,
      '/tenants/tenant-a/restores/restore-1'
    )

    expect(await screen.findByText(/Geri yükleme · RestoredSalesDB/i)).toBeInTheDocument()
    expect(screen.getAllByText(/Geri yükleniyor · %65,5/i).length).toBeGreaterThanOrEqual(1)
    const cancelButton = screen.getByRole('button', { name: /Geri yüklemeyi iptal et/i })
    expect(cancelButton).toBeEnabled()

    fireEvent.click(cancelButton)
    expect(await screen.findByText(/Geri Yükleme iptal edilsin mi\?/i)).toBeInTheDocument()
  })

  it('sends the cancel request only after the operator confirms it, then says it was requested', async () => {
    vi.mocked(RestoreApi.cancelRestore).mockResolvedValue({ ...sampleRestore, cancellationRequestedAt: '2026-10-08T12:12:00Z' })
    renderWithClient(detailRoutes, '/tenants/tenant-a/restores/restore-1')
    fireEvent.click(await screen.findByRole('button', { name: /Geri yüklemeyi iptal et/i }))
    expect(RestoreApi.cancelRestore).not.toHaveBeenCalled()
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    await waitFor(() => expect(RestoreApi.cancelRestore).toHaveBeenCalledWith('tenant-a', 'restore-1'))
    expect(await screen.findByText(/İptal isteği iletildi/)).toBeInTheDocument()
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  it('shows an in-flight cancellation once, not as two stacked notices', async () => {
    const requested = { ...sampleRestore, cancellationRequestedAt: '2026-10-08T12:12:00Z' }
    vi.mocked(RestoreApi.cancelRestore).mockResolvedValue(requested)
    renderWithClient(detailRoutes, '/tenants/tenant-a/restores/restore-1')
    fireEvent.click(await screen.findByRole('button', { name: /Geri yüklemeyi iptal et/i }))
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(requested)
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    expect(await screen.findByText(/İptal istendi; işlem henüz sona ermedi/)).toBeInTheDocument()
    expect(screen.queryByText(/İptal isteği iletildi/)).not.toBeInTheDocument()
  })

  it('keeps the cancel dialog open with the reason when the request fails', async () => {
    vi.mocked(RestoreApi.cancelRestore).mockRejectedValue(new ApiError(409, { code: 'restore_conflict' }))
    renderWithClient(detailRoutes, '/tenants/tenant-a/restores/restore-1')
    fireEvent.click(await screen.findByRole('button', { name: /Geri yüklemeyi iptal et/i }))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    expect(await within(screen.getByRole('alertdialog')).findByRole('alert')).toBeInTheDocument()
  })

  it('links back to the restores list by its name and shows the source backup once, not again under the options', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByRole('link', { name: 'Geri yüklemeler' })).toHaveAttribute('href', '/tenants/tenant-a/restores')
    expect(await screen.findAllByRole('link', { name: /^SalesDB/ })).toHaveLength(1)
    fireEvent.click(screen.getByRole('tab', { name: 'Seçenekler' }))
    expect(screen.queryByRole('link', { name: /^SalesDB/ })).not.toBeInTheDocument()
  })

  it('renders warning when restore failed or cancelled that database may not be healthy', async () => {
    const failedRestore: RestoreView = {
      ...sampleRestore,
      status: 'Cancelled',
      targetState: 'PartiallyRestored',
      failureCode: 'Cancelled',
      targetStateSummary: 'The restore was cancelled.',
    }
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failedRestore)

    renderWithClient(
      <Routes>
        <Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} />
      </Routes>,
      '/tenants/tenant-a/restores/restore-1'
    )

    expect(await screen.findByText(/veritabanının sağlıklı olduğunu göstermez/i)).toBeInTheDocument()
    expect(screen.getByText(/Kısmen geri yüklendi/i)).toBeInTheDocument()
  })

  const detailRoutes = <Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>
  const detailUrl = '/tenants/tenant-a/restores/restore-1'
  const visibleLeaves = (text: string) => [...document.body.querySelectorAll('*')].filter(node => node.children.length === 0 && node.textContent?.includes(text) && !node.closest('[role="region"][aria-label="Teknik ayrıntılar"]'))
  const failed: RestoreView = { ...sampleRestore, status: 'Failed', targetState: 'PartiallyRestored', failureCode: 'SqlRestoreFailed', completedAt: '2026-10-08T12:20:00Z' }

  it('names the source backup and the backup computer, and never shows ids or codes outside the technical details', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByRole('link', { name: /^SalesDB/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    expect(screen.getByText('SQL Server Agent 1')).toBeInTheDocument()
    expect(screen.getByText(/Kısmen geri yüklendi/)).toBeInTheDocument()
    for (const raw of ['restore-1', 'artifact-1', 'agent-1', 'replica-1', 'PartiallyRestored', 'SqlRestoreFailed', 'localhost']) expect(visibleLeaves(raw), raw).toEqual([])
  })

  it('names the failed part of a chain restore with its type and reason', async () => {
    const part = (ordinal: number, backupType: string, outcome: string, failureCode: string | null) => ({ ordinal, artifactId: `artifact-${ordinal}`, replicaId: `replica-${ordinal}`, backupType, outcome, failureCode })
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({ ...failed, failureCode: 'ReplicaUnavailable', result: { preCheck: [], warnings: [], fileMappings: [], checksumVerified: false, backupVerified: false, parts: [part(1, 'Full', 'NotApplied', null), part(2, 'TransactionLog', 'Failed', 'replica-checksum-mismatch')] } } as unknown as RestoreView)
    renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByText(/2\. parça \(İşlem günlüğü yedeği\): Kopyanın içeriği yedekle eşleşmiyor\./)).toBeInTheDocument()
  })

  it('keeps the technical details collapsed and copyable as one block', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(detailRoutes, detailUrl)
    await screen.findByRole('link', { name: /^SalesDB/ })
    expect(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' }).length).toBeGreaterThan(0)
    expect(technicalRegions()).toHaveLength(0)
    for (const label of ['Geri yükleme kimliği', 'Yedek dosyası kimliği', 'Yedekleme bilgisayarı kimliği', 'Yedek kopyası kimliği', 'Hedef durumu kodu', 'Hedef sunucu']) {
      expect(screen.queryByRole('button', { name: 'Kopyala' }), label).not.toBeInTheDocument()
      const details = await technicalWith(`${label}:`)
      expect(details.getByRole('button', { name: 'Kopyala' }), label).toBeInTheDocument()
      await closeTechnical()
    }
  })

  it('carries the previous target and mode into the wizard when a failed restore is retried', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const Landing = () => <output data-testid="prefill">{JSON.stringify((useLocation().state as { restorePrefill?: unknown } | null)?.restorePrefill)}</output>
    render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[detailUrl]}><Routes>
      <Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} />
      <Route path="/tenants/:tenantId/backup-runs/:id/restore" element={<Landing />} />
    </Routes></MemoryRouter></QueryClientProvider>)
    fireEvent.click(await screen.findByRole('link', { name: 'Yeniden dene' }))
    const prefill = JSON.parse((await screen.findByTestId('prefill')).textContent ?? '')
    expect(prefill).toMatchObject({ agentId: failed.agentId, mode: failed.mode, databaseName: failed.databaseName, target: { host: failed.target.host } })
  })

  it('tells a failed restore in one plain sentence without the raw code', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(detailRoutes, detailUrl)
    const notice = await screen.findByRole('alert')
    expect(within(notice).queryByText('SqlRestoreFailed')).not.toBeInTheDocument()
    expect(screen.queryByText('SqlRestoreFailed')).not.toBeInTheDocument()
    expect((await technicalWith('SqlRestoreFailed')).getByText('SqlRestoreFailed')).toBeInTheDocument()
  })

  it('keeps source safety options and attempt progress accessible in their tabs', async () => {
    renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByRole('heading', { name: /Geri yükleme · RestoredSalesDB/i })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Seçenekler' }))
    expect(screen.getByText("Etkin bağlantıları sonlandır")).toBeInTheDocument()
    expect(screen.queryByText("Geri yükleme için silmeye karşı korunuyor")).not.toBeInTheDocument()
    expect((await technicalWith("Geri yükleme için silmeye karşı korunuyor")).getByText("Geri yükleme için silmeye karşı korunuyor")).toBeVisible()
    await closeTechnical()
    fireEvent.click(screen.getByRole('tab', { name: 'Denemeler' }))
    expect(screen.getByRole('article', { name: '1. deneme' })).toBeInTheDocument()
    expect(screen.getByRole('progressbar', { name: '1. deneme ilerlemesi' })).toHaveAttribute('aria-valuenow', '65.5')
    fireEvent.click(screen.getByRole('tab', { name: 'Doğrulama sonucu' }))
    expect(screen.getByText(/Doğrulama sonucu henüz bildirilmedi/)).toBeInTheDocument()
  })

  it('names every reported check in plain words and keeps engine ids and warning codes in the technical details', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, status: 'Succeeded',
      result: { checksumVerified: true, backupVerified: true, databaseState: 'ONLINE', targetStateNote: null, preCheck: [{ checkId: 'restore.disk-space', status: 'Passed', reasonCode: 'ok', message: 'Enough.' }], warnings: [{ code: 'SomeWarning', message: 'x' }], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null },
    })
    renderWithClient(detailRoutes, detailUrl)
    await screen.findByRole('heading', { name: /Geri yükleme · RestoredSalesDB/i })
    fireEvent.click(screen.getByRole('tab', { name: 'Doğrulama sonucu' }))
    expect(screen.getByText('Disk alanı')).toBeInTheDocument()
    for (const raw of ['restore.disk-space', 'SomeWarning']) expect(visibleLeaves(raw), raw).toEqual([])
    for (const raw of ['restore.disk-space', 'SomeWarning']) {
      expect(screen.queryByText(raw), raw).not.toBeInTheDocument()
      expect((await technicalWith(raw)).getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
      await closeTechnical()
    }
  })
  it('shows clock-change warnings once on the result summary', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, status: 'Succeeded',
      result: { checksumVerified: true, backupVerified: true, databaseState: 'ONLINE', targetStateNote: null, preCheck: [],
        warnings: [{ code: 'clock-changed-near-chosen-time', message: 'The source clock changed 60 minutes before the chosen time.' }],
        sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null },
    })
    renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findAllByText(/Kaynak sunucunun saati seçilen zamana yakın bir anda değişti/)).toHaveLength(1)
    fireEvent.click(screen.getByRole('tab', { name: 'Doğrulama sonucu' }))
    expect(screen.queryByText(/Kaynak sunucunun saati seçilen zamana yakın bir anda değişti/)).toBeNull()
  })
})

const wizardRoutes = <Routes><Route path="/tenants/:tenantId/backup-runs/:id/restore" element={<RestoreWizardPage />} /></Routes>
const wizardUrl = '/tenants/tenant-a/backup-runs/run-1/restore'
const passedPrecheck = (id: string): RestoreView => ({ ...sampleRestore, id, purpose: 'Precheck', status: 'Succeeded' })
const stepperCurrent = () => screen.getByRole('listitem', { current: 'step' }).textContent ?? ''
const stepLabels = () => within(screen.getByRole('navigation', { name: 'Adımlar' })).getAllByRole('listitem').map((item) => item.textContent?.replace(/^\d+/, '').replace(/ \((?:tamamlandı|geçerli adım)\)$/, ''))
const next = () => screen.findByRole('button', { name: /Devam et/i })
const startButton = () => screen.findByRole('button', { name: /Geri yüklemeyi başlat/i })
async function reachConfirmStep(how: 'new' | 'replace' = 'new') {
  const continueButton = await next()
  if (how === 'replace') {
    fireEvent.click(screen.getByRole('button', { name: /Yerine geç/i }))
    await waitFor(() => expect(RestoreApi.startRestoreDiscovery).toHaveBeenCalled())
  }
  fireEvent.click(continueButton)
  await startButton()
}
const twoEligibleAgents: RestoreTargetsResponse = { ...sampleTargets, agents: [sampleTargets.agents[0]!, { ...sampleTargets.agents[0]!, agentId: 'agent-3', hostName: 'SQL Server Agent 3' }] }
const sentPrecheck = () => vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[0]![2]!

describe('RestoreWizardPage', () => {
  beforeEach(() => {
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(passedPrecheck('precheck-1'))
    vi.mocked(RestoreApi.getRestore).mockImplementation((_tenantId, id) => Promise.resolve(id === 'precheck-1' ? passedPrecheck(id) : sampleRestore))
    vi.mocked(RestoreApi.startRestoreDiscovery).mockResolvedValue({ ...sampleRestore, id: 'discovery-1' })
  })

  it('names the page after what it restores and links back to the backup file', async () => {
    const view = renderWithClient(wizardRoutes, wizardUrl)
    expect(await screen.findByRole('heading', { level: 1, name: 'Veritabanını geri yükle' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Yedekleme denemeleri' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
    expect(screen.getByRole('link', { name: /^SalesDB/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    view.unmount()
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system' })
    renderWithClient(wizardRoutes, wizardUrl)
    expect(await screen.findByRole('heading', { level: 1, name: 'Dosyaları geri yükle' })).toBeInTheDocument()
  })

  it('has two screens, Nereye ve nasıl and Onay, when only one computer fits, and asks for the computer first when several do', async () => {
    const view = renderWithClient(wizardRoutes, wizardUrl)
    await next()
    expect(screen.queryByRole('combobox', { name: 'Yedekleme bilgisayarı' })).not.toBeInTheDocument()
    expect(stepLabels()).toEqual(['Nereye ve nasıl', 'Onay'])
    expect(stepperCurrent()).toMatch(/Nereye ve nasıl/)
    view.unmount()
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue(twoEligibleAgents)
    renderWithClient(wizardRoutes, wizardUrl)
    expect(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toBeInTheDocument()
    expect(stepLabels()).toEqual(['Kaynak', 'Nereye ve nasıl', 'Onay'])
    fireEvent.click(await next())
    expect(stepperCurrent()).toMatch(/Nereye ve nasıl/)
  })

  it('defaults to the backup\'s own server and a new database, with the replacement marked risky', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    expect(screen.getByRole('radio', { name: /Yedeğin alındığı sunucu \(localhost:1433\)/ })).toBeChecked()
    expect(screen.queryByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/)).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Yeni veritabanı/ })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByLabelText(/^Yeni veritabanı adı/)).toHaveValue('SalesDB_restored')
    expect(screen.getByRole('button', { name: /Yerine geç.*riskli/ })).toHaveAttribute('aria-pressed', 'false')
  })

  it('asks only for the address of another server, and for a login only when SQL Server needs one', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('radio', { name: 'Başka sunucu' }))
    expect(screen.getByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/)).toBeInTheDocument()
    for (const gone of [/Bağlantı Noktası/, /Windows kimlik doğrulaması/, /Şifrele/, /Sertifika/]) expect(screen.queryByLabelText(gone)).not.toBeInTheDocument()
    expect(screen.queryByRole('checkbox', { name: /Sunucu Sertifikasına Güven/ })).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Veritabanı kullanıcı adı')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Kullanıcı adı ve parola gerekiyor' }))
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toBeInTheDocument()
  })

  it('starts from the target and mode of a retried restore, without a precheck until the operator continues', async () => {
    const target = { host: 'other-sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: true }
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[{ pathname: wizardUrl, state: { restorePrefill: { agentId: 'agent-1', target, mode: 'ReplaceExistingDatabase', databaseName: 'SalesDB' } } }]}>{wizardRoutes}</MemoryRouter></QueryClientProvider>)
    const continueButton = await next()
    expect(screen.getByText(/Önceki geri yüklemenin bilgisayarı, hedef sunucusu ve modu dolduruldu/)).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: 'Başka sunucu' })).toBeChecked()
    expect(screen.getByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/)).toHaveValue('other-sql')
    expect(screen.getByRole('button', { name: /Yerine geç/i })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByDisplayValue('SalesDB')).toBeInTheDocument()
    expect(RestoreApi.startRestorePrecheck).not.toHaveBeenCalled()
    fireEvent.click(continueButton)
    await startButton()
    expect(sentPrecheck()).toMatchObject({ agentId: 'agent-1', mode: 'ReplaceExistingDatabase', databaseName: 'SalesDB', target: { host: 'other-sql', trustServerCertificate: false } })
  })

  it.each([
    { engine: 'mssql' as const, how: 'new' as const, terminate: false, target: { host: 'other-sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false } },
    { engine: 'mssql' as const, how: 'replace' as const, terminate: true, target: { host: 'other-sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false } },
  ])('sends the job constants for another $engine server ($how)', async ({ how, terminate, target }) => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('radio', { name: 'Başka sunucu' }))
    fireEvent.change(screen.getByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/), { target: { value: 'other-sql' } })
    if (how === 'replace') {
      fireEvent.click(screen.getByRole('button', { name: /Yerine geç/i }))
      await waitFor(() => expect(RestoreApi.startRestoreDiscovery).toHaveBeenCalled())
    }
    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    await startButton()
    expect(sentPrecheck()).toEqual({
      agentId: 'agent-1', target, databaseName: how === 'replace' ? 'SalesDB' : 'SalesDB_restored',
      mode: how === 'replace' ? 'ReplaceExistingDatabase' : 'NewDatabase',
      options: { terminateActiveConnections: terminate, verifyChecksum: true, verifyBackup: true },
    })
    expect(vi.mocked(RestoreApi.startRestoreDiscovery).mock.calls.every((call) => call[2].target.port === null && call[2].target.trustServerCertificate === false)).toBe(true)
  })

  it('sends the pinned PostgreSQL values for another server and rejects identifiers over 63 UTF-8 bytes', async () => {
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'postgres', targets: [] })
    renderWithClient(wizardRoutes, wizardUrl)
    const host = await screen.findByLabelText(/^PostgreSQL Sunucusu/)
    expect(screen.getByRole('radio', { name: 'Başka sunucu' })).toBeChecked()
    expect(screen.getByRole('radio', { name: /Yedeğin alındığı sunucu/ })).toBeDisabled()
    expect(screen.queryByLabelText(/Bağlantı Noktası/)).not.toBeInTheDocument()
    const run = screen.getByRole('button', { name: /Devam et/i })
    expect(run).toBeDisabled()
    fireEvent.change(screen.getByLabelText("Veritabanı kullanıcı adı"), { target: { value: 'pg_user' } })
    fireEvent.change(screen.getByLabelText("Veritabanı parolası"), { target: { value: 'pg-secret' } })
    fireEvent.click(screen.getByRole('button', { name: 'Girişi kaydet' }))
    expect(await screen.findByText('Sunucu adresini girin.')).toBeInTheDocument()
    expect(RestoreApi.storeDatabaseLogin).not.toHaveBeenCalled()
    expect(screen.queryByText('Bu hedef için kayıtlı bir veritabanı girişi seçili.')).not.toBeInTheDocument()
    fireEvent.change(host, { target: { value: 'pg-target' } })
    vi.mocked(RestoreApi.storeDatabaseLogin).mockResolvedValue({ reference: 'pg-restore' })
    fireEvent.change(screen.getByLabelText("Veritabanı kullanıcı adı"), { target: { value: 'pg_user' } })
    fireEvent.change(screen.getByLabelText("Veritabanı parolası"), { target: { value: 'pg-secret' } })
    expect(run).toBeDisabled()
    expect(screen.getByText(/henüz kaydedilmedi/)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Girişi kaydet' }))
    await waitFor(() => expect(RestoreApi.storeDatabaseLogin).toHaveBeenCalledWith('tenant-a', expect.any(String), { userName: 'pg_user', password: 'pg-secret' }))
    await waitFor(() => expect(run).toBeEnabled())
    fireEvent.change(screen.getByLabelText(/^Yeni veritabanı adı/), { target: { value: '数'.repeat(22) } })
    expect(run).toBeDisabled()
    fireEvent.change(screen.getByLabelText(/^Yeni veritabanı adı/), { target: { value: '数'.repeat(21) } })
    fireEvent.click(run)
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(1))
    expect(sentPrecheck()).toEqual(expect.objectContaining({
      databaseName: '数'.repeat(21),
      target: { host: 'pg-target', port: 5432, integratedSecurity: false, databaseCredentialReference: 'pg-restore', encrypt: true, trustServerCertificate: false },
      options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true },
    }))
  })

  it('has no certificate trust box up front and no verification options anywhere in the form', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('radio', { name: 'Başka sunucu' }))
    fireEvent.click(screen.getByRole('button', { name: /Yerine geç/i }))
    expect(screen.getAllByRole('checkbox')).toHaveLength(2)
    expect(screen.getByRole('checkbox', { name: 'Bağlantıyı şifrele' })).toBeChecked()
    expect(screen.queryByText(/Sertifika/i)).not.toBeInTheDocument()
    expect(screen.queryByText(/Açık bağlantıları kapat$/)).not.toBeInTheDocument()
    expect(screen.queryByText(/RESTORE VERIFYONLY|SHA-256/)).not.toBeInTheDocument()
  })

  it('runs the pre-check by itself on continuing and shows its result on Onay, with the source and the exact target', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    expect(screen.queryByRole('button', { name: /Ön Kontrolü Çalıştır/i })).not.toBeInTheDocument()
    await reachConfirmStep()
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(1)
    expect(stepperCurrent()).toMatch(/Onay/)
    expect(await screen.findByText(/Tüm ön kontroller başarıyla tamamlandı/i)).toBeInTheDocument()
    const source = screen.getByRole('region', { name: 'Yedek dosyası bilgisi' })
    expect(within(source).getByText(/SalesDB/)).toBeInTheDocument()
    expect(within(source).getByText('Kopyanın bütünlüğü doğrulandı.')).toBeInTheDocument()
    expect(screen.getByText('localhost:1433')).toBeInTheDocument()
    expect(screen.getByText('SalesDB_restored')).toBeInTheDocument()
    expect(screen.queryByText('artifact-1')).not.toBeInTheDocument()
    expect((await technicalWith('artifact-1')).getAllByText('artifact-1')).toHaveLength(1)
  })

  it('asks for the target server and the mode in one card', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    const card = await screen.findByRole('region', { name: 'Nereye ve nasıl geri yüklensin?' })
    expect(within(card).getByRole('radio', { name: 'Başka sunucu' })).toBeInTheDocument()
    expect(within(card).getByRole('button', { name: /Yeni veritabanı/ })).toBeInTheDocument()
    expect(within(card).getByRole('textbox', { name: /Yeni veritabanı adı/ })).toBeInTheDocument()
  })

  it('folds the passed pre-checks away on Onay', async () => {
    const passed = passedPrecheck('precheck-1')
    const view: RestoreView = { ...passed, result: { checksumVerified: true, backupVerified: true, databaseState: null, targetStateNote: null, preCheck: [{ checkId: 'restore.disk-space', status: 'Passed', reasonCode: 'ok', message: 'Enough.' }], warnings: [], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null } }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(view)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(view)
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    await screen.findByText(/Tüm ön kontroller başarıyla tamamlandı/i)
    expect(screen.getByText(/Geçen kontroller \(\d+\)/).closest('details')).not.toHaveAttribute('open')
  })

  it('names the mode choice as a group', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    const group = await screen.findByRole('group', { name: 'Geri yükleme şekli' })
    expect(within(group).getByRole('button', { name: /Yeni veritabanı/ })).toBeInTheDocument()
    expect(within(group).getByRole('button', { name: /Yerine geç/ })).toBeInTheDocument()
  })

  it('tells what to do when the database list cannot be loaded for an unknown reason', async () => {
    vi.mocked(RestoreApi.startRestoreDiscovery).mockRejectedValue(new ApiError(422, { error: 'agent_capability_missing' }))
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('button', { name: /Yerine geç/ }))
    expect(await screen.findByText('Veritabanı listesi alınamadı. Yedekleme bilgisayarı çevrimdışı olabilir; veritabanının adını yazın.')).toBeInTheDocument()
    expect(screen.queryByText(/aşağıdaki kodu/)).not.toBeInTheDocument()
  })

  it('does not count a skipped pre-check as passed and says why it was skipped', async () => {
    const check = (checkId: string, status: 'Passed' | 'Failed' | 'Skipped') => ({ checkId, status, reasonCode: 'x', message: 'm' })
    const failed: RestoreView = { ...sampleRestore, id: 'failed-precheck', purpose: 'Precheck', status: 'Failed', failureCode: 'StorageUnavailable', result: { checksumVerified: false, backupVerified: false, databaseState: null, targetStateNote: null, preCheck: [check('server.reachable', 'Passed'), check('restore.database-name', 'Failed'), check('restore.disk-space', 'Skipped')], warnings: [], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null } }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(failed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await next())
    const skipped = await screen.findByText('Disk alanı')
    expect(skipped.closest('details')).toBeNull()
    expect(screen.getByText('Önceki bir kontrol başarısız olduğu için değerlendirilmedi.')).toBeInTheDocument()
    expect(screen.getByText('Geçen kontroller (1)')).toBeInTheDocument()
  })

  it('does not carry a typed name over when switching between new and replace', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    const name = () => screen.getByRole<HTMLInputElement>('textbox', { name: /veritabanı/i })
    fireEvent.change(name(), { target: { value: 'typed_new' } })
    fireEvent.click(screen.getByRole('button', { name: /Yerine geç/ }))
    await waitFor(() => expect(name().value).toBe('SalesDB'))
    fireEvent.change(name(), { target: { value: 'typed_replace' } })
    fireEvent.click(screen.getByRole('button', { name: /Yeni veritabanı Mevcut/ }))
    await waitFor(() => expect(name().value).toBe('SalesDB_restored'))
  })

  it('runs the pre-check again for a change made after it passed', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    fireEvent.click(screen.getByRole('button', { name: '← Geri' }))
    fireEvent.change(screen.getByRole('textbox', { name: /Yeni veritabanı adı/ }), { target: { value: 'other_name' } })
    fireEvent.click(await next())
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2))
    expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[1]![2]!.databaseName).toBe('other_name')
  })

  it('puts a failed pre-check above the form with the failed checks first', async () => {
    const check = (checkId: string, status: 'Warning' | 'Failed') => ({ checkId, status, reasonCode: 'x', message: 'm' })
    const failed: RestoreView = { ...sampleRestore, id: 'failed-precheck', purpose: 'Precheck', status: 'Failed', failureCode: 'StorageUnavailable', result: { checksumVerified: false, backupVerified: false, databaseState: null, targetStateNote: null, preCheck: [check('restore.target-sessions', 'Warning'), check('restore.disk-space', 'Failed')], warnings: [], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null } }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(failed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await next())
    const disk = await screen.findByText('Disk alanı')
    const follows = (first: Node, second: Node) => Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING)
    expect(follows(disk, screen.getByText('Hedefteki açık bağlantılar'))).toBe(true)
    expect(follows(disk, screen.getByRole('region', { name: 'Nereye ve nasıl geri yüklensin?' }))).toBe(true)
    expect(document.querySelector('[data-sticky-actions]')).toContainElement(screen.getByRole('button', { name: /Devam et/ }))
  })

  it('does not reach Onay when the pre-check fails, and says why in the error pattern', async () => {
    const failed: RestoreView = { ...sampleRestore, id: 'failed-precheck', purpose: 'Precheck', status: 'Failed', failureCode: 'StorageUnavailable', reason: null }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(failed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await next())
    expect(await screen.findByText(/Ön kontrol başarısız oldu/)).toBeInTheDocument()
    expect(screen.getAllByRole('alert').length).toBeGreaterThan(0)
    expect(stepperCurrent()).toMatch(/Nereye ve nasıl/)
    expect(screen.queryByRole('button', { name: /Geri yüklemeyi başlat/i })).not.toBeInTheDocument()
    expect(RestoreApi.startRestore).not.toHaveBeenCalled()
  })

  it('offers the closed "trust anyway" step only for an untrusted certificate, and trusts it for this restore only', async () => {
    const untrusted: RestoreView = { ...sampleRestore, id: 'untrusted-precheck', purpose: 'Precheck', status: 'Failed', failureCode: 'ServerCertificateUntrusted' }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValueOnce(untrusted).mockResolvedValue(passedPrecheck('precheck-1'))
    vi.mocked(RestoreApi.getRestore).mockImplementation((_tenantId, id) => Promise.resolve(id === 'precheck-1' ? passedPrecheck(id) : untrusted))
    const view = renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('radio', { name: 'Başka sunucu' }))
    fireEvent.change(screen.getByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/), { target: { value: 'other-sql' } })
    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    const summary = await screen.findByText('Bu sunucunun sertifikasına yine de güven')
    expect(screen.getByText('Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.')).toBeInTheDocument()
    expect(summary.closest('details')).not.toHaveAttribute('open')
    expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[0]![2]!.target.trustServerCertificate).toBe(false)
    fireEvent.click(summary)
    fireEvent.click(screen.getByRole('button', { name: 'Güven ve yeniden dene' }))
    await startButton()
    const trusted = { host: 'other-sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: true }
    expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[1]![2]!.target).toEqual(trusted)
    fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({ target: trusted, precheckId: 'precheck-1' }), expect.any(String)))
    view.unmount()
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    fireEvent.click(screen.getByRole('radio', { name: 'Başka sunucu' }))
    fireEvent.change(screen.getByLabelText(/^Ana Makine \/ Veritabanı Sunucusu/), { target: { value: 'other-sql' } })
    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(3))
    expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[2]![2]!.target.trustServerCertificate).toBe(false)
  })

  it.each(['StorageUnavailable', 'AuthenticationFailed', 'DatabaseUnavailable', 'PreCheckFailed'])('does not offer to trust a certificate for the general %s failure', async (failureCode) => {
    const failed: RestoreView = { ...sampleRestore, id: 'failed-precheck', purpose: 'Precheck', status: 'Failed', failureCode }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(failed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await next())
    expect(await screen.findByText(/Ön kontrol başarısız oldu/)).toBeInTheDocument()
    expect(screen.queryByText('Bu sunucunun sertifikasına yine de güven')).not.toBeInTheDocument()
    expect(screen.queryByText(/yalnızca kendi sunucunuz olduğundan eminseniz/)).not.toBeInTheDocument()
  })

  describe('PostgreSQL', () => {
    const pgTargets: RestoreTargetsResponse = { ...sampleTargets, engine: 'postgres', targets: [] }
    beforeEach(() => vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue(pgTargets))
    const unnamed = { ...sampleArtifact, databaseName: null }
    const pgRun = () => makeRun({ id: 'run-1', status: 'Succeeded', attempts: [{ ...makeRun().attempts[0]!, artifacts: [unnamed] }] })

    async function fillAlternate() {
      fireEvent.change(await screen.findByLabelText(/^PostgreSQL Sunucusu/), { target: { value: 'pg-target' } })
      vi.mocked(RestoreApi.storeDatabaseLogin).mockResolvedValue({ reference: 'pg-restore' })
      fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'pg_user' } })
      fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'pg-secret' } })
      fireEvent.click(screen.getByRole('button', { name: 'Girişi kaydet' }))
      await waitFor(() => expect(screen.getByRole('button', { name: /Devam et/i })).toBeEnabled())
    }

    it('names the database from the run when the artifact has no name, and explains the restore in two plain sentences with the full text collapsed', async () => {
      vi.mocked(BackupApi.getBackup).mockResolvedValue(pgRun())
      renderWithClient(wizardRoutes, wizardUrl)
      const source = await screen.findByRole('region', { name: 'Yedek dosyası bilgisi' })
      expect(within(source).getByText(/Uygulama/)).toBeInTheDocument()
      expect(within(source).queryByText(/Bilinmeyen veritabanı/)).not.toBeInTheDocument()
      expect(within(source).getByText('Yedek, seçtiğiniz veritabanına geri yüklenir. Mevcut bir veritabanının üzerine yazmak için ayrıca onay istenir.')).toBeInTheDocument()
      expect(screen.queryByText(/pg_restore içindeki SQL/)).not.toBeInTheDocument()
      fireEvent.click(within(source).getByRole('button', { name: 'Teknik ayrıntılar' }))
      expect(within(source).getByText(/pg_restore içindeki SQL/)).toBeInTheDocument()
      expect(within(source).getByText(/WAL\/PITR desteklenmez/)).toBeInTheDocument()
    })

    it('offers "Bağlantıyı şifrele" for another server (on by default) and sends the choice with the check', async () => {
      renderWithClient(wizardRoutes, wizardUrl)
      const encrypt = await screen.findByRole('checkbox', { name: 'Bağlantıyı şifrele' })
      expect(encrypt).toBeChecked()
      fireEvent.click(encrypt)
      await fillAlternate()
      fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
      await startButton()
      expect(sentPrecheck().target).toEqual({ host: 'pg-target', port: 5432, integratedSecurity: false, databaseCredentialReference: 'pg-restore', encrypt: false, trustServerCertificate: false })
    })

    it('trusts an unverifiable certificate for this restore only, on request', async () => {
      const untrusted: RestoreView = { ...sampleRestore, id: 'untrusted-precheck', purpose: 'Precheck', status: 'Failed', failureCode: 'ServerCertificateUntrusted' }
      vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValueOnce(untrusted).mockResolvedValue(passedPrecheck('precheck-1'))
      vi.mocked(RestoreApi.getRestore).mockImplementation((_tenantId, id) => Promise.resolve(id === 'precheck-1' ? passedPrecheck(id) : untrusted))
      renderWithClient(wizardRoutes, wizardUrl)
      await fillAlternate()
      fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
      fireEvent.click(await screen.findByText('Bu sunucunun sertifikasına yine de güven'))
      fireEvent.click(screen.getByRole('button', { name: 'Güven ve yeniden dene' }))
      await startButton()
      expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[0]![2]!.target).toEqual(expect.objectContaining({ encrypt: true, trustServerCertificate: false }))
      expect(vi.mocked(RestoreApi.startRestorePrecheck).mock.calls[1]![2]!.target).toEqual(expect.objectContaining({ encrypt: true, trustServerCertificate: true }))
    })

    const failedWith = (failureCode: string | null, reasonCode: string): RestoreView => ({
      ...sampleRestore, id: 'pg-failed', purpose: 'Precheck', status: 'Failed', failureCode,
      result: { checksumVerified: true, backupVerified: true, databaseState: null, targetStateNote: null, preCheck: [{ checkId: 'postgres.restore', status: 'Failed', reasonCode, message: 'English backend message.' }], warnings: [], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null },
    })
    async function runFailed(view: RestoreView) {
      vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(view)
      vi.mocked(RestoreApi.getRestore).mockResolvedValue(view)
      renderWithClient(wizardRoutes, wizardUrl)
      await fillAlternate()
      fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    }

    it('says the server offers no encrypted connection instead of asking to check the computer', async () => {
      await runFailed(failedWith('DatabaseUnavailable', 'server_tls_unavailable'))
      await screen.findByText(/Ön kontrol başarısız oldu/)
      expect(screen.getAllByText(describeFailure('server_tls_unavailable').what).length).toBeGreaterThan(0)
      expect(screen.queryByText(/Bilgisayarın açık ve ağa bağlı olduğundan emin olun/)).not.toBeInTheDocument()
    })

    it('states the missing superuser privilege in the precheck table instead of an unexpected-failure text', async () => {
      await runFailed(failedWith('PermissionDenied', 'restore-role-privilege'))
      await screen.findByText(/Ön kontrol başarısız oldu/)
      expect(screen.getAllByText(/süper kullanıcı \(superuser\) gerekir/).length).toBeGreaterThan(0)
      expect(screen.queryByText(/Beklenmeyen bir sorun oluştu/)).not.toBeInTheDocument()
    })

    it('shows the generic unexpected-failure text, never "geçici olarak kullanılamıyor", for an unmapped reason', async () => {
      await runFailed(failedWith('DatabaseUnavailable', 'some-new-reason'))
      await screen.findByText(/Ön kontrol başarısız oldu/)
      expect(screen.getAllByText(/Beklenmeyen bir sorun oluştu/).length).toBeGreaterThan(0)
      expect(screen.queryByText(/geçici olarak kullanılamıyor/)).not.toBeInTheDocument()
    })
  })

  it('shows the check running on the first screen until it ends', async () => {
    const running = { ...sampleRestore, id: 'running-precheck', purpose: 'Precheck' as const, status: 'Running' as const }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(running)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(running)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await next())
    expect(await screen.findByText('Ön kontrol çalışıyor…')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Geri yüklemeyi başlat/i })).not.toBeInTheDocument()
  })

  it('uses a new precheck idempotency key after correcting wizard input', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    fireEvent.click(screen.getByRole('button', { name: /^← Geri/i }))
    fireEvent.change(screen.getByLabelText(/^Yeni veritabanı adı/), { target: { value: 'CorrectedDB' } })
    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2))
    const calls = vi.mocked(RestoreApi.startRestorePrecheck).mock.calls
    expect(calls[1]![2]!.databaseName).toBe('CorrectedDB')
    expect(calls[1]![3]!).not.toBe(calls[0]![3]!)
  })

  it.each(['CentralStorage', 'BackendRelayed', 'AgentLocal'] as const)('uses the eligible %s agent through precheck and execution', async (sourceAccess) => {
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({
      ...sampleTargets,
      agents: [sampleTargets.agents[1]!, { ...sampleTargets.agents[0]!, sourceAccess }],
    })
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      agentId: 'agent-1', target: sampleTargets.targets[0]!.target, databaseName: 'SalesDB_restored', mode: 'NewDatabase',
    }), expect.any(String))
    fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalled())
    expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      agentId: 'agent-1', target: sampleTargets.targets[0]!.target, precheckId: 'precheck-1',
    }), expect.any(String))
  })

  it('blocks an ineligible agent without sending a precheck and allows an eligible selection', async () => {
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...twoEligibleAgents, agents: [sampleTargets.agents[1]!, ...twoEligibleAgents.agents] })
    renderWithClient(wizardRoutes, wizardUrl)
    const selector = await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })
    fireEvent.change(selector, { target: { value: 'agent-2' } })
    const proceed = screen.getByRole('button', { name: /Devam et/i })
    expect(proceed).toBeDisabled()
    fireEvent.click(proceed)
    expect(RestoreApi.startRestorePrecheck).not.toHaveBeenCalled()
    expect(RestoreApi.startRestore).not.toHaveBeenCalled()
    fireEvent.change(selector, { target: { value: 'agent-1' } })
    expect(proceed).toBeEnabled()
  })

  it('keeps identifiers out of the way: they are collapsed by default and copyable', async () => {
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    expect(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' }).length).toBeGreaterThan(0)
    expect(screen.queryByText('artifact-1')).not.toBeInTheDocument()
    const dialog = await technicalWith('artifact-1')
    expect(dialog.getByText('artifact-1')).toBeInTheDocument()
    expect(dialog.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })

  it('does not let a check that no longer matches the settings start the restore', async () => {
    const prechecks = { 'precheck-1': passedPrecheck('precheck-1'), 'precheck-2': passedPrecheck('precheck-2') }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValueOnce(prechecks['precheck-1']).mockResolvedValueOnce(prechecks['precheck-2'])
    vi.mocked(RestoreApi.getRestore).mockImplementation((_tenantId, id) => Promise.resolve(prechecks[id as keyof typeof prechecks] ?? sampleRestore))
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    fireEvent.click(screen.getByRole('button', { name: /^← Geri/i }))

    fireEvent.change(screen.getByLabelText(/^Yeni veritabanı adı/), { target: { value: 'CorrectedDB' } })
    expect(screen.queryByRole('button', { name: /Geri yüklemeyi başlat/i })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    fireEvent.click(await startButton())
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(1))
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2)
    expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({ databaseName: 'CorrectedDB', precheckId: 'precheck-2' }), expect.any(String))
  })

  it('names the original database by default for Yerine geç, warns in plain words and blocks the replacement until the name is typed', async () => {
    vi.mocked(RestoreApi.startRestore).mockResolvedValue(sampleRestore)
    renderWithClient(wizardRoutes, wizardUrl)
    await next()
    expect(screen.getByRole('button', { name: /Yeni veritabanı/i })).toHaveAccessibleDescription(/dokunulmaz/i)
    fireEvent.click(screen.getByRole('button', { name: /Yerine geç/i }))
    await waitFor(() => expect(RestoreApi.startRestoreDiscovery).toHaveBeenCalledTimes(1))
    expect(screen.getByText(/Veri kaybı riski/i)).toBeInTheDocument()
    expect(screen.getByText('Açık bağlantılar kapatılacak ve mevcut veritabanının üzerine yazılacak.')).toBeInTheDocument()
    expect(screen.getByRole('textbox', { name: 'Yerine geçilecek veritabanı' })).toHaveValue('SalesDB')

    fireEvent.click(screen.getByRole('button', { name: /Devam et/i }))
    fireEvent.click(await startButton())
    expect(RestoreApi.startRestore).not.toHaveBeenCalled()

    const dialog = await screen.findByRole('alertdialog')
    const confirm = within(dialog).getByRole('button', { name: /Üzerine yaz ve geri yükle/i })
    const input = within(dialog).getByRole('textbox')
    expect(confirm).toBeDisabled()
    for (const wrong of ['wrong-db-name', 'salesdb', 'SalesDB ']) {
      fireEvent.change(input, { target: { value: wrong } })
      expect(confirm).toBeDisabled()
    }
    fireEvent.click(confirm)
    expect(RestoreApi.startRestore).not.toHaveBeenCalled()

    fireEvent.change(input, { target: { value: 'SalesDB' } })
    expect(confirm).toBeEnabled()
    fireEvent.click(confirm)
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(1))
    expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      mode: 'ReplaceExistingDatabase', databaseName: 'SalesDB', confirmOverwrite: 'SalesDB', precheckId: 'precheck-1',
      options: { terminateActiveConnections: true, verifyChecksum: true, verifyBackup: true },
    }), expect.any(String))
  })

  it('starts a new database without asking for a typed name', async () => {
    vi.mocked(RestoreApi.startRestore).mockResolvedValue(sampleRestore)
    renderWithClient(wizardRoutes, wizardUrl)
    await reachConfirmStep()
    fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(1))
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(vi.mocked(RestoreApi.startRestore).mock.calls[0]![2]!.confirmOverwrite).toBeUndefined()
    expect(vi.mocked(RestoreApi.startRestore).mock.calls[0]![2]!.options).toEqual({ terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true })
  })

  describe('when starting the restore fails', () => {
    it('retries with the same idempotency key after an interrupted request, so no second restore is created', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new TypeError('network down')).mockResolvedValueOnce(sampleRestore)
      renderWithClient(wizardRoutes, wizardUrl)
      await reachConfirmStep()
      fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
      const retry = await screen.findByRole('button', { name: /Tekrar dene/i })
      expect(await screen.findByRole('alert')).toBeInTheDocument()
      fireEvent.click(retry)
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).toBe(calls[0]![3]!)
      expect(calls[1]![2]!).toEqual(calls[0]![2]!)
    })
    it('uses a new idempotency key after the server rejected the request', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new ApiError(409, { code: 'restore_conflict' })).mockResolvedValueOnce(sampleRestore)
      renderWithClient(wizardRoutes, wizardUrl)
      await reachConfirmStep()
      fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
      expect(await screen.findByRole('alert')).toBeInTheDocument()
      fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).not.toBe(calls[0]![3]!)
    })
    it('keeps the same key when a replacement is retried from its confirmation dialog', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new TypeError('network down')).mockResolvedValueOnce(sampleRestore)
      renderWithClient(wizardRoutes, wizardUrl)
      await reachConfirmStep('replace')
      fireEvent.click(screen.getByRole('button', { name: /Geri yüklemeyi başlat/i }))
      const dialog = await screen.findByRole('alertdialog')
      fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'SalesDB' } })
      fireEvent.click(within(dialog).getByRole('button', { name: /Üzerine yaz ve geri yükle/i }))
      await waitFor(() => expect(within(dialog).getByRole('alert')).toBeInTheDocument())
      fireEvent.click(within(dialog).getByRole('button', { name: /Tekrar dene/i }))
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).toBe(calls[0]![3]!)
    })
  })
})

describe('file archive restore', () => {
  const passed: RestoreView = { ...sampleRestore, id: 'file-precheck', purpose: 'Precheck', status: 'Succeeded', options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true, files: { paths: null, relativeDirectory: '' } } }
  beforeEach(() => {
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system' })
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(passed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(passed)
  })

  it('shows persisted file selections in restore history and detail instead of database mode labels', async () => {
    const fileRestore: RestoreView = {
      ...sampleRestore,
      status: 'Running',
      cancellationRequestedAt: '2026-10-08T12:05:00Z',
      options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true, files: { paths: ['reports', 'notes.txt'], relativeDirectory: 'recovery' } },
      attempts: [{ ...sampleRestore.attempts[0]!, targetState: 'NotModified' }],
    }
    listRestores({ ...sampleRestorePage, items: [fileRestore] })
    const list = renderWithClient(<RestoresPage />)
    expect(await screen.findByText('Dosya / klasör geri yükleme')).toBeInTheDocument()
    expect(screen.getByText('recovery')).toBeInTheDocument()
    list.unmount()
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(fileRestore)
    const { container, unmount } = renderWithClient(<Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>, '/tenants/tenant-a/restores/restore-1')
    await screen.findByRole('heading', { name: /Geri yükleme · RestoredSalesDB/ })
    expect(screen.getByText(/hedef dosyaların durumu bekleniyor/)).toBeInTheDocument()
    expect(screen.queryByText(/veritabanının durumu bekleniyor/)).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Seçenekler' }))
    expect(screen.getByText('reports, notes.txt')).toBeInTheDocument()
    expect(screen.getByText('recovery')).toBeInTheDocument()
    expect(screen.queryByText('Etkin bağlantıları sonlandır')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Denemeler' }))
    expect(screen.getByText('Hedef dosyaların durumu')).toBeInTheDocument()
    expect(screen.queryByText('Hedef veritabanının durumu')).not.toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
    unmount()

    vi.mocked(RestoreApi.getRestore).mockResolvedValue({ ...fileRestore, cancellationRequestedAt: null })
    renderWithClient(<Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>, '/tenants/tenant-a/restores/restore-1')
    fireEvent.click(await screen.findByRole('button', { name: 'Geri yüklemeyi iptal et' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText(/Hedef klasördeki dosyalar etkilenir/)).toBeInTheDocument()
    expect(within(dialog).queryByText(/Hedef veritabanı etkilenir/)).not.toBeInTheDocument()
  })

  it('shows the job name instead of unknown file source in the restore wizard header and summary', async () => {
    const unnamedFileArtifact = { ...sampleArtifact, databaseName: null, jobName: null }
    vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({
      id: 'run-1',
      jobName: 'Ofis Belgeleri',
      status: 'Succeeded',
      configuration: { ...makeRun().configuration, engine: 'file-system', database: 'Belgeler' },
      attempts: [{ ...makeRun().attempts[0]!, artifacts: [unnamedFileArtifact] }],
    }))
    const { container } = renderWithClient(fileWizard, wizardUrl)
    await screen.findByRole('radio', { name: 'Tüm dosya ve klasörler' })
    expect(screen.getAllByText(/Ofis Belgeleri/).length).toBeGreaterThan(0)
    expect(screen.queryByText(/Bilinmeyen dosya kaynağı/)).not.toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })
  it('warns in the restore wizard when the backup has skipped files, with no accessibility violations', async () => {
    vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({
      id: 'run-1', status: 'Succeeded', skippedFiles: { count: 3, items: [{ path: 'a.txt', reason: 'AccessDenied' }] },
      configuration: { ...makeRun().configuration, engine: 'file-system', database: 'Belgeler' },
      attempts: [{ ...makeRun().attempts[0]!, artifacts: [sampleArtifact] }],
    }))
    const { container } = renderWithClient(fileWizard, wizardUrl)
    await screen.findByRole('radio', { name: 'Tüm dosya ve klasörler' })
    expect(screen.getByText('Bu yedekte 3 dosya alınamadı.')).toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })

  const fileWizard = <Routes><Route path="/tenants/:tenantId/backup-runs/:id/restore" element={<RestoreWizardPage />} /><Route path="/tenants/:tenantId/restores/:id" element={<p>File restore started</p>} /></Routes>
  const next = () => fireEvent.click(screen.getByRole('button', { name: /Devam et/ }))
  async function reachFileConfirmStep(overwrite = false) {
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    if (overwrite) fireEvent.click(screen.getByRole('checkbox', { name: 'Mevcut dosyaların üzerine yazmaya izin ver' }))
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
  }
  const twoComputers = () => vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system', agents: [sampleTargets.agents[0]!, { ...sampleTargets.agents[0]!, agentId: 'agent-3', hostName: 'Second Agent' }] })

  it('has the three screens Ne, Nereye and Onay, skipping Kaynak when one computer fits, and runs the check on the way to Onay', async () => {
    renderWithClient(fileWizard, wizardUrl)
    await screen.findByRole('radio', { name: 'Tüm dosya ve klasörler' })
    const steps = screen.getByRole('listitem', { current: 'step' }).parentElement?.textContent ?? ''
    expect(steps).toMatch(/Ne.*Nereye.*Onay/)
    expect(steps).not.toMatch(/Kaynak/)
    expect(stepperCurrent()).toMatch(/Ne/)
    next()
    expect(stepperCurrent()).toMatch(/Nereye/)
    expect(RestoreApi.startRestorePrecheck).not.toHaveBeenCalled()
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
    expect(stepperCurrent()).toMatch(/Onay/)
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(1)
    expect(screen.getByText(/Tüm ön kontroller başarıyla tamamlandı/)).toBeInTheDocument()
  })

  it('asks for the computer on Kaynak first when more than one fits', async () => {
    twoComputers()
    renderWithClient(fileWizard, wizardUrl)
    await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })
    expect(stepperCurrent()).toMatch(/Kaynak/)
    next()
    expect(stepperCurrent()).toMatch(/Ne/)
  })

  it('blocks an ineligible computer from going past Kaynak', async () => {
    twoComputers()
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.change(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' }), { target: { value: '' } })
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
    expect(RestoreApi.startRestorePrecheck).not.toHaveBeenCalled()
  })

  it('does not go to Onay when the check fails, and shows why', async () => {
    const failed: RestoreView = { ...passed, id: 'failed-precheck', status: 'Failed', failureCode: 'StorageUnavailable' }
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(failed)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(failed)
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    next()
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(1))
    expect(await screen.findByRole('alert')).toBeInTheDocument()
    expect(stepperCurrent()).toMatch(/Nereye/)
    expect(screen.queryByRole('button', { name: 'Dosyaları geri yükle' })).not.toBeInTheDocument()
  })

  it('shows no file source reference or target folder field and sends none from the user', async () => {
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    expect(screen.queryByLabelText(/Hedef dosya kaynağı referansı/)).not.toBeInTheDocument()
    expect(screen.queryByLabelText(/Hedef göreli klasör/)).not.toBeInTheDocument()
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
    expect(screen.queryByText('Hedef dosya kaynağı referansı')).not.toBeInTheDocument()
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      databaseName: 'SalesDB', mode: 'NewDatabase',
      options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true, files: { paths: null, relativeDirectory: '@ready-restore' } },
    }), expect.any(String))
  })

  it('displays the agent ready restore path and falls back to restored when an older agent omits readyRestoreRelativeDirectory', async () => {
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    expect(screen.getByText('/var/lib/backup-platform-agent/restored')).toBeInTheDocument()
    cleanup()

    const legacyAgent = { ...sampleTargets.agents[0]!, readyRestoreRelativeDirectory: null, readyRestorePath: null }
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system', agents: [legacyAgent] })
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    expect(screen.queryByText('/var/lib/backup-platform-agent/restored')).not.toBeInTheDocument()
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
    expect(RestoreApi.startRestorePrecheck).toHaveBeenLastCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      databaseName: 'SalesDB', mode: 'NewDatabase',
      options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true, files: { paths: null, relativeDirectory: 'restored' } },
    }), expect.any(String))
  })

  it('restores the whole directory to its original location, asking for the name only right before the overwrite starts', async () => {
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    fireEvent.click(await screen.findByRole('radio', { name: 'Özgün konum' }))
    fireEvent.click(screen.getByRole('checkbox', { name: 'Mevcut dosyaların üzerine yazmaya izin ver' }))
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      agentId: 'agent-1', databaseName: 'SalesDB', mode: 'ReplaceExistingDatabase',
      target: expect.objectContaining({ host: 'localhost', port: null, integratedSecurity: true, databaseCredentialReference: null }),
      options: { terminateActiveConnections: false, verifyChecksum: true, verifyBackup: true, files: { paths: null, relativeDirectory: '' } },
    }), expect.any(String))
    fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
    expect(RestoreApi.startRestore).not.toHaveBeenCalled()
    const dialog = await screen.findByRole('alertdialog')
    const confirm = within(dialog).getByRole('button', { name: /Üzerine yaz ve geri yükle/ })
    const input = within(dialog).getByRole('textbox')
    expect(confirm).toBeDisabled()
    for (const wrong of ['wrong', 'salesdb', 'SalesDB ']) {
      fireEvent.change(input, { target: { value: wrong } })
      expect(confirm).toBeDisabled()
    }
    fireEvent.change(input, { target: { value: 'SalesDB' } })
    fireEvent.click(confirm)
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      precheckId: 'file-precheck', confirmOverwrite: 'SalesDB', options: expect.objectContaining({ files: { paths: null, relativeDirectory: '' } }),
    }), expect.any(String)))
    expect(await screen.findByText('File restore started')).toBeInTheDocument()
  })

  it('starts a restore that overwrites nothing without asking for a typed name', async () => {
    renderWithClient(fileWizard, wizardUrl)
    await reachFileConfirmStep()
    fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(1))
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(vi.mocked(RestoreApi.startRestore).mock.calls[0]![2]!.confirmOverwrite).toBeUndefined()
  })

  it('restores only selected paths under the alternate folder and discards a check that no longer matches the settings', async () => {
    vi.mocked(ArtifactApi.listBackupFiles).mockResolvedValue({
      path: '',
      items: [
        { name: 'reports', path: 'reports', isFolder: true, sizeBytes: 4096, modifiedUtc: '2026-10-08T12:00:00Z' },
        { name: 'notes.txt', path: 'notes.txt', isFolder: false, sizeBytes: 512, modifiedUtc: '2026-10-08T12:00:00Z' },
        { name: 'other.txt', path: 'other.txt', isFolder: false, sizeBytes: 256, modifiedUtc: '2026-10-08T12:00:00Z' },
      ],
      page: 1,
      pageSize: 100,
      totalCount: 3,
      skippedEntries: 0,
    })
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('radio', { name: 'Seçili dosya ve klasörler' }))
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
    fireEvent.click(await screen.findByRole('checkbox', { name: 'reports klasörünü seç' }))
    fireEvent.click(screen.getByRole('checkbox', { name: 'notes.txt dosyasını seç' }))
    next()
    next()
    await screen.findByRole('button', { name: 'Dosyaları geri yükle' })
    expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      databaseName: 'SalesDB', mode: 'NewDatabase', options: expect.objectContaining({ files: { paths: ['reports', 'notes.txt'], relativeDirectory: '@ready-restore' } }),
    }), expect.any(String))

    fireEvent.click(screen.getByRole('button', { name: /^← Geri/ }))
    fireEvent.click(screen.getByRole('button', { name: /^← Geri/ }))
    fireEvent.click(await screen.findByRole('button', { name: 'Seçimi temizle' }))
    fireEvent.click(screen.getByRole('checkbox', { name: 'other.txt dosyasını seç' }))
    next()
    next()
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2))
    fireEvent.click(await screen.findByRole('button', { name: 'Dosyaları geri yükle' }))
    await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledWith('tenant-a', 'artifact-1', expect.objectContaining({
      databaseName: 'SalesDB', precheckId: 'file-precheck', options: expect.objectContaining({ files: { paths: ['other.txt'], relativeDirectory: '@ready-restore' } }),
    }), expect.any(String)))
  })

  it('keeps the same idempotency key when a precheck request has an uncertain outcome', async () => {
    vi.mocked(RestoreApi.startRestorePrecheck).mockRejectedValueOnce(new Error('timeout')).mockResolvedValue(passed)
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    next()
    const retry = await screen.findByRole('button', { name: /Tekrar dene/ })
    await waitFor(() => expect(retry).toBeEnabled())
    fireEvent.click(retry)
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2))
    const calls = vi.mocked(RestoreApi.startRestorePrecheck).mock.calls
    expect(calls[1]![3]!).toBe(calls[0]![3]!)
  })

  it('uses a new precheck key after the settings changed', async () => {
    vi.mocked(ArtifactApi.listBackupFiles).mockResolvedValue({
      path: '',
      items: [{ name: 'notes.txt', path: 'notes.txt', isFolder: false, sizeBytes: 512, modifiedUtc: '2026-10-08T12:00:00Z' }],
      page: 1,
      pageSize: 100,
      totalCount: 1,
      skippedEntries: 0,
    })
    vi.mocked(RestoreApi.startRestorePrecheck).mockRejectedValueOnce(new Error('timeout')).mockResolvedValue(passed)
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    next()
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(1))
    await screen.findByRole('button', { name: /Tekrar dene/ })
    fireEvent.click(screen.getByRole('button', { name: /^← Geri/ }))
    fireEvent.click(screen.getByRole('radio', { name: 'Seçili dosya ve klasörler' }))
    fireEvent.click(await screen.findByRole('checkbox', { name: 'notes.txt dosyasını seç' }))
    next()
    next()
    await waitFor(() => expect(RestoreApi.startRestorePrecheck).toHaveBeenCalledTimes(2))
    const calls = vi.mocked(RestoreApi.startRestorePrecheck).mock.calls
    expect(calls[1]![3]!).not.toBe(calls[0]![3]!)
  })

  describe('when starting the restore fails', () => {
    it('retries with the same idempotency key after an interrupted request, so no second restore is created', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new TypeError('network down')).mockResolvedValueOnce(sampleRestore)
      renderWithClient(fileWizard, wizardUrl)
      await reachFileConfirmStep()
      fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
      const retry = await screen.findByRole('button', { name: /Tekrar dene/i })
      expect(await screen.findByRole('alert')).toBeInTheDocument()
      fireEvent.click(retry)
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).toBe(calls[0]![3]!)
      expect(calls[1]![2]!).toEqual(calls[0]![2]!)
    })
    it('uses a new idempotency key after the server rejected the request', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new ApiError(409, { code: 'restore_conflict' })).mockResolvedValueOnce(sampleRestore)
      renderWithClient(fileWizard, wizardUrl)
      await reachFileConfirmStep()
      fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
      expect(await screen.findByRole('alert')).toBeInTheDocument()
      fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).not.toBe(calls[0]![3]!)
    })
    it('keeps the same key when an overwrite is retried from its confirmation dialog', async () => {
      vi.mocked(RestoreApi.startRestore).mockRejectedValueOnce(new TypeError('network down')).mockResolvedValueOnce(sampleRestore)
      renderWithClient(fileWizard, wizardUrl)
      await reachFileConfirmStep(true)
      fireEvent.click(screen.getByRole('button', { name: 'Dosyaları geri yükle' }))
      const dialog = await screen.findByRole('alertdialog')
      fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'SalesDB' } })
      fireEvent.click(within(dialog).getByRole('button', { name: /Üzerine yaz ve geri yükle/ }))
      await waitFor(() => expect(within(dialog).getByRole('alert')).toBeInTheDocument())
      fireEvent.click(within(dialog).getByRole('button', { name: /Tekrar dene/i }))
      await waitFor(() => expect(RestoreApi.startRestore).toHaveBeenCalledTimes(2))
      const calls = vi.mocked(RestoreApi.startRestore).mock.calls
      expect(calls[1]![3]!).toBe(calls[0]![3]!)
    })
  })

  it('keeps identifiers collapsed and copyable on every step', async () => {
    renderWithClient(fileWizard, wizardUrl)
    await screen.findByRole('radio', { name: 'Tüm dosya ve klasörler' })
    expect(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' }).length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: 'Kopyala' })).not.toBeInTheDocument()
    expect((await technicalWith('Yedek dosyası kimliği:')).getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
    await closeTechnical()
    await reachFileConfirmStep()
    expect(technicalRegions()).toHaveLength(0)
    expect(screen.queryByRole('button', { name: 'Kopyala' })).not.toBeInTheDocument()
    expect((await technicalWith('Yedekleme bilgisayarı kimliği:')).getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })

  it('disables original location when its source-agent mapping is unavailable', async () => {
    vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system', targets: [] })
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    expect(await screen.findByRole('radio', { name: 'Özgün konum' })).toBeDisabled()
    expect(screen.getByRole('radio', { name: 'Alternatif konum' })).toBeChecked()
  })

  it('offers the chosen backup folders and works even when the source computer is offline, showing one alert at a time', async () => {
    const customerOnly = { ...sampleArtifact, replicas: sampleArtifact.replicas.map(replica => ({ ...replica, storageProvider: 'local' })) }
    vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({ id: 'run-1', status: 'Succeeded', agentId: 'agent-1',
      configuration: { database: 'computer', engine: 'file-system', host: '', port: null, destinations: [], files: { paths: ['Muhasebe', 'docs/rapor.txt'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' } },
      attempts: [{ ...makeRun().attempts[0]!, artifacts: [customerOnly] }] }))
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('radio', { name: 'Seçili dosya ve klasörler' }))
    expect(screen.getByText('Bu yedeğin içeriği sunucudan listelenemediği için tek tek dosyalar seçilemez; yedeklenen klasörlerden seçim yapabilirsiniz.')).toBeVisible()
    expect(screen.getByRole('checkbox', { name: 'Muhasebe' })).toBeInTheDocument()
    expect(screen.getByRole('checkbox', { name: 'docs/rapor.txt' })).toBeInTheDocument()
    expect(screen.getByRole('tree', { name: 'Dosya ve klasörler' })).toBeInTheDocument()
    expect(screen.queryByRole('textbox', { name: /yol/ })).not.toBeInTheDocument()
    expect(screen.getAllByRole('alert')).toHaveLength(1)
    fireEvent.click(screen.getByRole('checkbox', { name: 'Muhasebe' }))
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeEnabled()
    await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
    fireEvent.click(screen.getByRole('checkbox', { name: 'diger' }))
    expect(screen.getAllByRole('alert')).toHaveLength(1)
    expect(screen.getByRole('alert')).toHaveTextContent('Seçtiğiniz öğe yedeğin kapsamında değil. Yalnızca yedeklenen klasörlerden seçin.')
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
  })

  it('names the backed-up root folder without exposing the dot path', async () => {
    const customerOnly = { ...sampleArtifact, replicas: sampleArtifact.replicas.map(replica => ({ ...replica, storageProvider: 'local' })) }
    vi.mocked(BackupApi.getBackup).mockResolvedValue(makeRun({ id: 'run-1', status: 'Succeeded', agentId: 'agent-1',
      configuration: { database: 'computer', engine: 'file-system', host: '', port: null, destinations: [], files: { paths: ['.'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' } },
      attempts: [{ ...makeRun().attempts[0]!, artifacts: [customerOnly] }] }))
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('radio', { name: 'Seçili dosya ve klasörler' }))
    expect(screen.queryByRole('checkbox', { name: '.' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Kök klasör' }))
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeEnabled()
  })

  it('says so in plain words when more than 256 paths are chosen', async () => {
    const items = Array.from({ length: 257 }, (_, index) => ({ name: `f${index}.txt`, path: `f${index}.txt`, isFolder: false, sizeBytes: 1, modifiedUtc: '2026-10-08T12:00:00Z' }))
    vi.mocked(ArtifactApi.listBackupFiles).mockResolvedValue({ path: '', items, page: 1, pageSize: 100, totalCount: items.length, skippedEntries: 0 })
    renderWithClient(fileWizard, wizardUrl)
    fireEvent.click(await screen.findByRole('radio', { name: 'Seçili dosya ve klasörler' }))
    expect(await screen.findByRole('checkbox', { name: 'f0.txt dosyasını seç' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Bu sayfadaki tüm öğeleri seç' }))
    expect(screen.getByText('En fazla 256 öğe seçebilirsiniz; klasörün tamamını seçmeyi deneyin.')).toBeVisible()
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
  })
})

describe('precheck verdict', () => {
  const check = (checkId: string, status: 'Passed' | 'Warning' | 'Failed' | 'Skipped', reasonCode: string) => ({ checkId, status, reasonCode, message: 'English backend message.' })
  const withChecks = (status: RestoreView['status'], preCheck: RestoreResult['preCheck']): RestoreView => ({
    ...sampleRestore, id: 'verdict', purpose: 'Precheck', status,
    result: { checksumVerified: true, backupVerified: true, databaseState: null, targetStateNote: null, preCheck, warnings: [], sourceBackup: null, targetServer: null, fileMappings: [], startedAt: null, finishedAt: null, restoreStartedAt: null, restoreFinishedAt: null },
  })
  const rawId = /\b(server|restore|staging|permission|database)\.[a-z-]+/
  const visibleRawIds = () => [...document.body.querySelectorAll('*')].filter(node => node.children.length === 0 && rawId.test(node.textContent ?? '') && !node.closest('[role="region"][aria-label="Teknik ayrıntılar"]'))

  beforeEach(() => vi.mocked(RestoreApi.getRestoreTargets).mockResolvedValue({ ...sampleTargets, engine: 'file-system' }))

  async function showVerdict(view: RestoreView) {
    vi.mocked(RestoreApi.startRestorePrecheck).mockResolvedValue(view)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue(view)
    renderWithClient(wizardRoutes, wizardUrl)
    fireEvent.click(await screen.findByRole('button', { name: /Devam et/ }))
    fireEvent.click(screen.getByRole('button', { name: /Devam et/ }))
  }

  it('names every check in plain words and keeps raw check ids in the collapsed technical details, copyable', async () => {
    await showVerdict(withChecks('Succeeded', [check('server.reachable', 'Passed', 'ok'), check('restore.target-sessions', 'Warning', 'sessions_open'), check('some.future-check', 'Passed', 'ok')]))
    await screen.findAllByRole('button', { name: 'Teknik ayrıntılar' })
    expect(visibleRawIds()).toEqual([])
    expect(screen.queryByText('some.future-check')).not.toBeInTheDocument()
    expect(screen.queryByText('restore.target-sessions')).not.toBeInTheDocument()
    expect(screen.getAllByRole('row').length).toBeGreaterThanOrEqual(4)
    const dialog = await technicalWith('restore.target-sessions')
    for (const id of ['server.reachable', 'restore.target-sessions', 'some.future-check']) expect(dialog.getByText(`${id}:`)).toBeInTheDocument()
    expect(dialog.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })

  it('explains a failed check in plain words without exposing its reason code', async () => {
    await showVerdict(withChecks('Failed', [check('restore.disk-space', 'Failed', 'InsufficientDiskSpace')]))
    await screen.findAllByRole('button', { name: 'Teknik ayrıntılar' })
    expect(visibleRawIds()).toEqual([])
    expect(screen.queryAllByText(/InsufficientDiskSpace/)).toEqual([])
    expect((await technicalWith(/InsufficientDiskSpace/)).getAllByText(/InsufficientDiskSpace/).length).toBeGreaterThan(0)
    await closeTechnical()
    expect(screen.getAllByText('Hedefte yeterli disk alanı yok.').length).toBeGreaterThan(0)
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
  })

  it('shows a repeated check once, however many times the agent reported it', async () => {
    await showVerdict(withChecks('Succeeded', [check('restore.target-sessions', 'Passed', 'ok'), check('server.reachable', 'Passed', 'ok'), check('restore.target-sessions', 'Passed', 'ok')]))
    await screen.findAllByRole('button', { name: 'Teknik ayrıntılar' })
    expect((await technicalWith('restore.target-sessions')).getAllByText('restore.target-sessions:')).toHaveLength(1)
    await closeTechnical()
  })

  it('keeps the worse status when one check is reported twice with different results', async () => {
    await showVerdict(withChecks('Failed', [check('restore.disk-space', 'Passed', 'ok'), check('restore.disk-space', 'Failed', 'InsufficientDiskSpace')]))
    await screen.findAllByRole('button', { name: 'Teknik ayrıntılar' })
    expect((await technicalWith('restore.disk-space')).getAllByText('restore.disk-space:')).toHaveLength(1)
    await closeTechnical()
    expect(screen.getAllByText('Hedefte yeterli disk alanı yok.').length).toBeGreaterThan(0)
    expect(screen.getByRole('button', { name: /Devam et/ })).toBeDisabled()
  })
})

it('offers one recheck for a failed precheck and no second retry inside the alert', () => {
  const recheck = vi.fn()
  render(<PrecheckResults data={{ ...sampleRestore, failureCode: 'VerificationFailed' }} failed passed={false} onRecheck={recheck} recheckDisabled={false} />)
  fireEvent.click(screen.getByRole('button', { name: 'Yeniden kontrol et' }))
  expect(recheck).toHaveBeenCalledOnce()
  expect(screen.getAllByRole('button', { name: /Yeniden (dene|kontrol et)/ })).toHaveLength(1)
  expect(within(screen.getByRole('alert')).queryByRole('button')).not.toBeInTheDocument()
})

describe('Restores pages on the shared design language', () => {
  const detailRoute = <Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>
  const detailUrl = '/tenants/tenant-a/restores/restore-1'
  const wizardRoute = <Routes><Route path="/tenants/:tenantId/backup-runs/:id/restore" element={<RestoreWizardPage />} /></Routes>
  const wizardPath = '/tenants/tenant-a/backup-runs/run-1/restore'
  const violations = async (container: HTMLElement) => (await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations

  it('sits under the shared Backup Center heading with one h1 and shows a table with status badges on a desktop', async () => {
    renderWithClient(<Routes><Route path="/tenants/:tenantId" element={<BackupCenterLayout />}><Route path="restores" element={<RestoresPage />} /></Route></Routes>, '/tenants/tenant-a/restores')
    expect(await screen.findByRole('table', { name: 'Geri yüklemeler' })).toBeInTheDocument()
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    expect(screen.getByRole('heading', { level: 1, name: 'Yedeklemeler' })).toBeInTheDocument()
    const table = await screen.findByRole('table', { name: 'Geri yüklemeler' })
    expect(within(table).getByText('Çalışıyor').closest('[data-variant]')).toHaveAttribute('data-variant', 'running')
  })

  it('keeps the history readable on a phone without a table', async () => {
    setViewport(false)
    renderWithClient(<RestoresPage />)
    expect(await screen.findByRole('link', { name: 'RestoredSalesDB' })).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('shows a failed restore as an error badge', async () => {
    listRestores({ ...sampleRestorePage, items: [{ ...sampleRestore, status: 'Failed' }] })
    renderWithClient(<RestoresPage />)
    const table = await screen.findByRole('table', { name: 'Geri yüklemeler' })
    expect(within(table).getByText('Başarısız').closest('[data-variant]')).toHaveAttribute('data-variant', 'error')
  })

  it('offers no cancellation on a phone but still shows the status', async () => {
    setViewport(false)
    renderWithClient(detailRoute, detailUrl)
    expect(await screen.findByRole('heading', { level: 1, name: /Geri yükleme · RestoredSalesDB/ })).toBeInTheDocument()
    expect(screen.getAllByText('Çalışıyor').length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: /Geri yüklemeyi iptal et/ })).not.toBeInTheDocument()
  })

  it('offers no retry link on a phone for a failed restore', async () => {
    setViewport(false)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({ ...sampleRestore, status: 'Failed', targetState: 'PartiallyRestored', failureCode: 'SqlRestoreFailed', completedAt: '2026-10-08T12:20:00Z' })
    renderWithClient(detailRoute, detailUrl)
    await screen.findByRole('region', { name: 'Geri yükleme sonucu uyarısı' })
    await waitFor(() => expect(ArtifactApi.getArtifact).toHaveBeenCalled())
    expect(screen.queryByRole('link', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })

  it('does not start a restore on a phone and keeps the way back to the backup', async () => {
    setViewport(false)
    renderWithClient(wizardRoute, wizardPath)
    expect(await screen.findByRole('heading', { level: 1 })).toBeInTheDocument()
    expect(await screen.findByRole('link', { name: /SalesDB|Yedekleme denemesi/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    expect(screen.queryByRole('button', { name: /Devam et/i })).not.toBeInTheDocument()
    expect(screen.queryByRole('group')).not.toBeInTheDocument()
  })

  it('tells a phone user in Turkish that starting a restore needs a wider screen', async () => {
    setViewport(false)
    renderWithClient(wizardRoute, wizardPath)
    expect(await screen.findByRole('status')).toHaveTextContent('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')
  })

  it('tells a phone user in English that starting a restore needs a wider screen', async () => {
    changeLanguage('en')
    setViewport(false)
    renderWithClient(wizardRoute, wizardPath)
    expect(await screen.findByRole('status')).toHaveTextContent('This action needs a wider screen. Use a computer or widen the window.')
  })

  it('shows no desktop-required message on a desktop', async () => {
    renderWithClient(wizardRoute, wizardPath)
    await next()
    expect(screen.queryByText(/masaüstü ekranı gerekir/)).not.toBeInTheDocument()
  })

  it('has no detectable accessibility violations on the list', async () => {
    const { container } = renderWithClient(<RestoresPage />)
    await screen.findByRole('table', { name: 'Geri yüklemeler' })
    expect(await violations(container)).toEqual([])
  })

  it('has no detectable accessibility violations on the empty list', async () => {
    listRestores({ items: [], totalCount: 0, page: 1, pageSize: 25 })
    const { container } = renderWithClient(<RestoresPage />)
    await screen.findByText(/Henüz geri yükleme yapılmadı/)
    expect(await violations(container)).toEqual([])
  })

  it('has no detectable accessibility violations on the detail page', async () => {
    const { container } = renderWithClient(detailRoute, detailUrl)
    await screen.findByRole('heading', { level: 1, name: /Geri yükleme · RestoredSalesDB/ })
    expect(await violations(container)).toEqual([])
  })

  it('has no detectable accessibility violations on the restore wizard', async () => {
    const { container } = renderWithClient(wizardRoute, wizardPath)
    await next()
    expect(await violations(container)).toEqual([])
  })
})

describe('restore detail chain and parts', () => {
  const detailRoutes = <Routes><Route path="/tenants/:tenantId/restores/:id" element={<RestoreDetailPage />} /></Routes>
  const detailUrl = '/tenants/tenant-a/restores/restore-1'
  const chainId = 'chain-11111111-1111-4111-8111-111111111111'
  const part = (ordinal: number, backupType: string, outcome: string, failureCode: string | null = null) =>
    ({ ordinal, artifactId: `artifact-${ordinal}`, replicaId: `replica-${ordinal}`, backupType, outcome, failureCode })
  const chainParts = [part(1, 'Full', 'Applied'), part(2, 'Differential', 'Applied'), part(3, 'TransactionLog', 'Failed', 'replica-checksum-mismatch')]

  it('lists the applied parts in a paged table with type, outcome and a plain failure reason', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, id: 'restore-1', status: 'Failed', failureCode: 'ReplicaUnavailable', chainId,
      result: { preCheck: [], warnings: [], fileMappings: [], checksumVerified: false, backupVerified: false,
        sourceBackup: { backupFinishedAt: '2026-12-24T11:00:00Z' }, parts: chainParts },
    } as unknown as RestoreView)
    const { container } = renderWithClient(detailRoutes, detailUrl)
    await screen.findByRole('heading', { level: 1, name: /Geri yükleme · RestoredSalesDB/ })
    expect(screen.getByText('Bu geri yükleme 3 parçadan oluşur; her parça zincirdeki bir yedektir ve sırayla uygulanır.')).toBeInTheDocument()
    expect(screen.getByText(/3\. parça \(İşlem günlüğü yedeği\): Kopyanın içeriği yedekle eşleşmiyor\./)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Parçalar' }))
    const table = screen.getByRole('table', { name: 'Uygulanan parçalar' })
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows.map(row => row.textContent)).toEqual([
      '1. parçaTam yedekUygulandı-',
      '2. parçaFark yedeğiUygulandı-',
      '3. parçaİşlem günlüğü yedeğiBaşarısızKopyanın içeriği yedekle eşleşmiyor.',
    ])
    expect(screen.getByText('Yedek tarihi: 24 Ara 2026 11:00')).toBeInTheDocument()
    expect(screen.queryByText(chainId)).not.toBeInTheDocument()
    expect(screen.queryByText('replica-checksum-mismatch')).not.toBeInTheDocument()
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
  })

  it('shows the one-part case for a restore of a single full backup', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, status: 'Succeeded', chainId, targetState: 'Online',
      result: { preCheck: [], warnings: [], fileMappings: [], checksumVerified: true, backupVerified: true, parts: [part(1, 'Full', 'Applied')] },
    } as unknown as RestoreView)
    renderWithClient(detailRoutes, detailUrl)
    await screen.findByText('Bu geri yükleme tek bir tam yedekten oluşur.')
    fireEvent.click(screen.getByRole('tab', { name: 'Parçalar' }))
    expect(within(screen.getByRole('table', { name: 'Uygulanan parçalar' })).getAllByRole('row')).toHaveLength(2)
  })

  it('pages one hundred parts ordered by part number', async () => {
    const parts = Array.from({ length: 100 }, (_, index) => part(index + 1, 'TransactionLog', index === 59 ? 'Failed' : 'Applied', index === 59 ? 'replica-checksum-mismatch' : null))
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, status: 'Failed', failureCode: 'ReplicaUnavailable',
      result: { preCheck: [], warnings: [], fileMappings: [], checksumVerified: false, backupVerified: false, parts },
    } as unknown as RestoreView)
    renderWithClient(detailRoutes, detailUrl)
    await screen.findByRole('tab', { name: 'Parçalar' })
    fireEvent.click(screen.getByRole('tab', { name: 'Parçalar' }))
    const table = screen.getByRole('table', { name: 'Uygulanan parçalar' })
    expect(within(table).getAllByRole('row').length).toBeLessThan(15)
    expect(screen.getByText(/100/)).toBeInTheDocument()
    fireEvent.click(screen.getAllByRole('button', { name: 'Sonuç' })[0]!)
    fireEvent.click(screen.getByRole('button', { name: 'Başarısız' }))
    expect(within(table).getAllByRole('row')).toHaveLength(2)
  })

  it('keeps the chain id and only the failed part LSN range under collapsed technical details', async () => {
    const partWithLsn = (ordinal: number, outcome: string, firstLsn: number, lastLsn: number) =>
      ({ id: `part-${ordinal}`, ordinal, artifactId: `artifact-${ordinal}`, replicaId: `replica-${ordinal}`, backupType: 'TransactionLog',
        firstLsn, lastLsn, outcome, createdAt: '2026-10-08T12:00:00Z', completedAt: '2026-10-08T12:05:00Z' })
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore, status: 'Failed', chainId,
      parts: [partWithLsn(1, 'Applied', 1000, 2000), partWithLsn(2, 'Failed', 3000, 4000)],
      result: { preCheck: [], warnings: [], fileMappings: [], checksumVerified: true, backupVerified: true, parts: [part(1, 'Full', 'Applied'), part(2, 'TransactionLog', 'Failed', 'replica-checksum-mismatch')] },
    } as unknown as RestoreView)
    renderWithClient(detailRoutes, detailUrl)
    await screen.findByRole('heading', { level: 1, name: /Geri yükleme · RestoredSalesDB/ })
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText(chainId)).toBeInTheDocument()
    expect(details.getByText('3000 - 4000')).toBeInTheDocument()
    expect(details.queryByText('1000 - 2000')).not.toBeInTheDocument()
  })

  it.each([
    ['Succeeded', 'Geri yüklenen an', 'Geri yüklenen an (UTC)'],
    ['Pending', 'Geri yükleme anı', 'Geri yükleme anı (UTC)'],
    ['Failed', 'Geri yükleme anı', 'Geri yükleme anı (UTC)'],
  ] as const)('shows the moment label for a %s restore in the job schedule time zone', async (status, summaryLabel, technicalLabel) => {
    vi.mocked(BackupJobApi.getBackupJob).mockResolvedValue({
      id: 'job-1',
      plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cron: '0 2 * * *', timeZone: 'Europe/Istanbul', graceMinutes: 30 } }] },
    } as never)
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({
      ...sampleRestore,
      status,
      effectiveTargetTime: '2026-12-25T12:47:00Z',
    })
    const { container } = renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByText(summaryLabel)).toBeInTheDocument()
    expect(await screen.findByText(/25 Ara 2026 15:47:00 \(UTC\+03:00\)/)).toBeInTheDocument()
    expect(screen.getByText(/Europe\/Istanbul/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText(`${technicalLabel}:`)).toBeInTheDocument()
    expect(details.getByText('2026-12-25T12:47:00Z')).toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })

  it('shows an offline notice with the last contact time when the computer goes offline during an active restore', async () => {
    vi.mocked(RestoreApi.getRestore).mockResolvedValue({ ...sampleRestore, status: 'Running' })
    vi.mocked(AgentApi.getAgents).mockResolvedValue([{
      agentId: 'agent-1',
      hostName: 'SQL-HOST-01',
      status: 'Active',
      connectivity: 'offline',
      operationalStatus: 'Offline',
      lastSeenAt: '2026-10-08T12:08:00Z',
      lastHeartbeatAt: '2026-10-08T12:09:00Z',
      lastConnectedAt: '2026-10-08T11:00:00Z',
      platform: 'Linux',
      agentVersion: '1.0.0',
      protocolVersion: '1',
      capabilityRevision: null,
      osDescription: null,
      runtimeVersion: null,
      enrolledAt: null,
      capabilitiesRevision: null,
      capabilitiesReportedAt: null,
      capabilities: [],
    }])
    const { container } = renderWithClient(detailRoutes, detailUrl)
    expect(await screen.findByText('Yedekleme bilgisayarı çevrimdışı')).toBeInTheDocument()
    expect(screen.getByText(/SQL-HOST-01 bilgisayarı çevrimdışı/)).toBeInTheDocument()
    expect(screen.getByText(/Son iletişim:/)).toBeInTheDocument()
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })

  it('shows file target write permission check and failure wording for file restores', async () => {
    const filePrecheckRestore: RestoreView = {
      ...sampleRestore,
      status: 'Failed',
      failureCode: 'FileTargetNotWritable',
      result: {
        checksumVerified: true,
        backupVerified: true,
        databaseState: null,
        targetStateNote: null,
        preCheck: [{ checkId: 'file-system.target-writable', status: 'Failed', reasonCode: 'file-target-not-writable', message: 'Access denied' }],
        warnings: [],
        sourceBackup: null,
        targetServer: null,
        fileMappings: [],
        startedAt: null,
        finishedAt: null,
        restoreStartedAt: null,
        restoreFinishedAt: null,
      },
    }
    const { container } = renderWithClient(<PrecheckResults data={filePrecheckRestore} failed passed={false} onRecheck={vi.fn()} recheckDisabled={false} fileArchive />)
    expect(screen.getByText('Hedef klasör yazma izni')).toBeInTheDocument()
    expect(screen.getAllByText('Hedef klasöre veya dosyalara yazma izni yok.').length).toBeGreaterThan(0)
    expect(await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } }).then((result) => result.violations)).toEqual([])
  })
})
