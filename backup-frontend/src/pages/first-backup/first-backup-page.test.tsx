import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent, { type UserEvent } from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, Route, RouterProvider } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createEnrollmentToken, getAgent, getAgentDistribution, getAgents, getEnrollmentTokenStatus } from '@/features/agents/api'
import { axeViolations } from '@/test/axe'
import { saveBackupJob, startJobRun } from '@/features/backup-jobs/api'
import { getBackup } from '@/features/backups/api'
import { makeRun } from '@/features/backups/test-data'
import { failureMessage } from '@/lib/api/failure-messages'
import { getRestore, getRestores, getRestoreTargets, startRestoreVerification } from '@/features/restores/api'
import { getDiscoveryAgents, getDiscoveryInstance, getDiscoveryInstances, rescanDiscoveryAgent } from '@/features/discovery/api'
import { makeDatabase, makeDetail, makeInstance, makeStatus, supportedAgent } from '@/features/discovery/test-fixtures'
import { createTenantConnection, getTenantConnections, getTenantProviders, testTenantConnection , getSftpFolders } from '@/features/storage-connections/api'
import { dialogCatalog, dialogConnection, passedTest } from '@/test/wizard-dialog-fixtures'
import { setViewportWidth } from '@/test/viewport'
import { catalog, makeConnection } from '@/features/storage-connections/test-fixtures'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota, noPlanQuota } from '@/features/storage/test-data'
import { useLocation } from 'react-router-dom'
import { FirstBackupPage } from './first-backup-page'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/agents/api')
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/backups/api')
vi.mock('@/features/restores/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/discovery/api')
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/file-browsing/file-tree-picker', () => ({
  FileTreePicker: ({ reference, onReferenceChange, selectedPaths, onSelectedChange }: { reference: string; onReferenceChange: (value: string) => void; selectedPaths: readonly string[]; onSelectedChange: (paths: string[]) => void }) =>
    <div>
      <input aria-label="Dosya kaynağı referansı" value={reference} onChange={event => onReferenceChange(event.target.value)} />
      <textarea aria-label="Seçilen dosya ve klasörler" value={selectedPaths.join('\n')} onChange={event => onSelectedChange(event.target.value.split('\n').filter(Boolean))} />
    </div>,
}))

function LocationState() { return <p>Bulunan veritabanları {JSON.stringify(useLocation().state)}</p> }
function mount(seed?: (client: QueryClient) => void) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  seed?.(client)
  const router = createMemoryRouter(createRoutesFromElements(<>
    <Route path="/tenants/:tenantId/first-backup" element={<FirstBackupPage />} />
    <Route path="/tenants/:tenantId" element={<p>Ana sayfa içeriği</p>} />
    <Route path="/tenants/:tenantId/backup-jobs/new" element={<p>İş sihirbazı</p>} />
    <Route path="/tenants/:tenantId/agents/databases" element={<LocationState />} />
  </>), { initialEntries: ['/tenants/tenant-a/first-backup'] })
  render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>)
  return { router, client }
}
const detail = makeDetail({ databases: [makeDatabase({ name: 'Muhasebe' }), makeDatabase({ name: 'CRM' }), makeDatabase({ name: 'master', isSystem: true })] })

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getAgents).mockResolvedValue([{ ...supportedAgent, connectivity: 'online', capabilities: [...supportedAgent.capabilities, { identifier: 'file-system.browse', support: 'Supported' }] }] as never)
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(getSftpFolders).mockResolvedValue({ loginFolder: '/home/ali', currentFolder: '/', resolvedBaseDirectory: '/home/ali/backup-platform', truncated: false, entries: [] })
  vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
  vi.mocked(rescanDiscoveryAgent).mockResolvedValue(makeStatus())
  vi.mocked(getDiscoveryInstances).mockResolvedValue({ items: [makeInstance()] })
  vi.mocked(getDiscoveryInstance).mockResolvedValue(detail)
  vi.mocked(saveBackupJob).mockImplementation(async (_tenant, input) => ({ id: `job-${input.configuration.database}` }) as never)
  vi.mocked(startJobRun).mockImplementation(async (_tenant, id) => makeRun({ id: `run-${id}` }))
  vi.mocked(getBackup).mockImplementation(async (_tenant, id) => makeRun({ id }))
  vi.mocked(getRestores).mockResolvedValue({ items: [], totalCount: 0, page: 1, pageSize: 10 })
})
const artifact = { id: 'artifact-1', jobId: 'job-Muhasebe', runId: 'run-job-Muhasebe', backupType: 'Full', state: 'Available', sizeBytes: 2_000_000, replicas: [{ id: 'r1', verificationState: 'Verified', usable: true }] }
const succeeded = (id: string) => makeRun({ id, status: 'Succeeded', completedAt: '2026-10-06T10:05:00Z', attempts: [{ ...makeRun().attempts[0]!, status: 'Succeeded', progressStage: 'Completed', progressPercent: 100, artifacts: [artifact as never] }] })

  async function pickServer() {
    fireEvent.click(await screen.findByRole('combobox', { name: 'Veritabanı sunucusu' }))
    fireEvent.click(await screen.findByRole('option', { name: /SQL Server \(default\)/ }))
  }

  async function pickDatabases(user: UserEvent, names = [/Muhasebe/]) {
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    await pickServer()
    for (const name of names) await user.click(await screen.findByRole('checkbox', { name }))
    await user.click(screen.getByRole('button', { name: /Seçimi uygula/ }))
    await screen.findByText('Seçilen kaynak')
  }

describe('first backup flow', () => {
  const next = () => fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
  const finishParts = () => { for (let i = 0; i < 5 && !screen.queryByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }); i++) next() }


  it('has no axe violations on the shared source step', async () => {
    mount()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    await screen.findByLabelText('Veritabanı sunucusu')
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('starts at the shared source step, lists found databases unticked, and the live summary omits values not chosen', async () => {
    const user = userEvent.setup()
    mount()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    await pickServer()
    expect(await screen.findByRole('checkbox', { name: /Muhasebe/ })).not.toBeChecked()
    expect(screen.getByRole('checkbox', { name: /CRM/ })).not.toBeChecked()
    expect(screen.getByRole('checkbox', { name: /master/ })).toBeDisabled()
    const live = within(screen.getByRole('complementary', { name: 'Canlı özet' }))
    expect(live.getByText('Bilgisayar')).toBeVisible()
    expect(live.queryByText('Kaynak')).not.toBeInTheDocument()
    await pickDatabases(user)
    expect(live.getByText('Bilgisayar')).toBeVisible()
    expect(live.getByText('Kaynak')).toBeVisible()
  })

  it('counts and highlights the same step across the whole first-backup route, going forward and back', async () => {
    const user = userEvent.setup()
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    const stepper = () => within(screen.getByRole('navigation', { name: 'Adımlar' })).getAllByRole('listitem')
    expect(stepper()).toHaveLength(4)
    expect(screen.getByRole('heading', { name: 'Adım 1 / 4: Kaynak' })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { current: 'step' })).toHaveTextContent('Kaynak')
    next()
    await screen.findByRole('heading', { name: 'Yedek nereye yazılsın?' })
    expect(screen.getByRole('heading', { name: 'Adım 2 / 4: Depolama' })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { current: 'step' })).toHaveTextContent('Depolama')
    fireEvent.click(screen.getByRole('button', { name: 'Geri' }))
    expect(await screen.findByRole('heading', { name: 'Adım 1 / 4: Kaynak' })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { current: 'step' })).toHaveTextContent('Kaynak')
  })

  it('picks files and folders from the tree, never from typed paths', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('radio', { name: /Dosya ve klasörler/ }))
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    fireEvent.change(screen.getByLabelText('Dosya kaynağı referansı'), { target: { value: 'documents' } })
    fireEvent.change(screen.getByLabelText('Seçilen dosya ve klasörler'), { target: { value: 'reports/2026' } })
    expect(screen.queryByLabelText('Yedeklenecek dosya ve klasörler')).not.toBeInTheDocument()
    next()
    expect(await screen.findByRole('heading', { name: 'Yedek nereye yazılsın?' })).toBeVisible()
  })
  it('uses the shared searchable picker for the backup computer', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    expect(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent')
  })


  it('offers a local disk from the computer, Google Drive, SFTP and S3 as destination actions', async () => {
    const user = userEvent.setup()
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next()
    await screen.findByRole('heading', { name: 'Yedek nereye yazılsın?' })
    for (const name of ['Yerel disk ekle', 'Google Drive ekle', 'SFTP ekle', 'S3 ekle']) expect(screen.getByRole('button', { name })).toBeVisible()
  })

  it('creates one job per pick and starts each first backup', async () => {
    const user = userEvent.setup()
    mount()
    await pickDatabases(user, [/Muhasebe/, /CRM/])
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next(); next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(2))
    expect(vi.mocked(saveBackupJob).mock.calls.map(call => call[1]!.name)).toEqual(['İlk yedek – Muhasebe', 'İlk yedek – CRM'])
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration).toMatchObject({ engine: 'mssql', database: 'Muhasebe', encryptionPolicy: 'Required' })
    await waitFor(() => expect(startJobRun).toHaveBeenCalledTimes(2))
    expect(vi.mocked(startJobRun).mock.calls.map(call => call[1])).toEqual(['job-Muhasebe', 'job-CRM'])
    expect(await screen.findByRole('progressbar', { name: 'İlk yedek – Muhasebe: ilerleme' })).toBeVisible()
  })

  it('shows the same failure sentence as the run page when the first backup fails', async () => {
    vi.mocked(getBackup).mockImplementation(async (_tenant, id) => makeRun({ id, status: 'Failed', reasonCode: 'PreCheckFailed' }))
    const user = userEvent.setup()
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next(); next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    expect(await screen.findByText(failureMessage('PreCheckFailed'))).toBeVisible()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows the finished result with size and time, then a trial restore that can be started as a new database', async () => {
    vi.mocked(getBackup).mockImplementation(async (_tenant, id) => succeeded(id))
    vi.mocked(getRestoreTargets).mockResolvedValue({ artifactId: 'artifact-1', sourceDatabase: 'Muhasebe', backupType: 'Full', sizeBytes: 1,
      agents: [{ agentId: 'agent-a', hostName: 'PC', status: 'Active', connectivity: 'online', canRestore: true, canPrecheck: true, canDiscover: true, canVerify: true, sourceEligible: true, sourceAccess: 'CentralStorage', rejectionCode: null }],
      targets: [{ jobId: 'job-Muhasebe', jobName: 'x', agentId: 'agent-a', database: 'Muhasebe', target: { host: 'h', port: 1433 } as never }] } as never)
    vi.mocked(startRestoreVerification).mockResolvedValue({ id: 'ver-1' } as never)
    vi.mocked(getRestore).mockResolvedValue({ id: 'ver-1', status: 'Running' } as never)
    const user = userEvent.setup()
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next(); next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    expect(await screen.findByText('İlk yedeğiniz alındı ve doğrulandı')).toBeVisible()
    expect(screen.getByText('2 MB')).toBeVisible()
    await user.click(await screen.findByRole('button', { name: 'Geri yüklemeyi dene' }))
    expect(startRestoreVerification).toHaveBeenCalledTimes(1)
    expect(await screen.findByRole('link', { name: 'Ayrıntı' })).toHaveAttribute('href', '/tenants/tenant-a/restores/ver-1')
  })

  it('skipping the trial restore confirms the choice without starting a restore', async () => {
    vi.mocked(getBackup).mockImplementation(async (_tenant, id) => succeeded(id))
    vi.mocked(getRestoreTargets).mockResolvedValue({ artifactId: 'artifact-1', sourceDatabase: 'Muhasebe', backupType: 'Full', sizeBytes: 1, engine: 'mssql', agents: [], targets: [] })
    const user = userEvent.setup()
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next(); next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    await user.click(await screen.findByRole('button', { name: 'Atla' }))
    expect(screen.getByText('Atlandı.')).toBeVisible()
    expect(startRestoreVerification).not.toHaveBeenCalled()
  })



  describe('adding a computer', () => {
    const windowsBrowser = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/150.0 Safari/537.36'
    const linuxBrowser = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/150.0 Safari/537.36'
    const computer = { ...supportedAgent, hostName: 'win11-virtual', connectivity: 'online' }
    const detailOf = (connectivity: string) => ({ ...computer, connectivity, osDescription: 'Windows 11', agentVersion: '1.0.0', platform: 'Windows' }) as never
    const expiresAt = new Date(Date.now() + 86_400_000).toISOString()
    const distribution = { serverUrl: 'https://backup.example', packages: { 'win-x64': true, 'linux-x64': true, 'win-x64-setup': false } }

    beforeEach(() => {
      vi.useFakeTimers({ shouldAdvanceTime: true })
      vi.spyOn(window.navigator, 'userAgent', 'get').mockReturnValue(windowsBrowser)
      vi.mocked(getAgents).mockResolvedValue([])
      vi.mocked(getAgentDistribution).mockResolvedValue(distribution as never)
      vi.mocked(createEnrollmentToken).mockResolvedValue({ tokenId: 'token-a', token: 'secret-key', expiresAt })
      vi.mocked(getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-a', expiresAt, state: 'Active', agentId: null })
      vi.mocked(getAgent).mockResolvedValue(detailOf('unknown'))
    })
    afterEach(() => { vi.useRealTimers() })

    const advance = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms) })
    async function issueCommand(name = 'win11-virtual') {
      fireEvent.change(await screen.findByRole('textbox', { name: 'Bilgisayarın adı' }), { target: { value: name } })
      await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Kurulum komutunu oluştur' })) })
    }
    const commandText = () => (screen.getByRole('textbox', { name: 'Tek kullanımlık kurulum komutu' }) as HTMLTextAreaElement).value

    it('is one screen: name, system defaulting to Windows, no command until asked, other ways closed', async () => {
      mount()
      expect(await screen.findByRole('heading', { name: 'Yedekleme bilgisayarı ekle' })).toBeVisible()
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
      expect(screen.getByRole('combobox', { name: 'İşletim sistemi' })).toHaveValue('Windows')
      expect(screen.getByRole('listitem', { current: 'step' })).toHaveTextContent('Kaynak')
      expect(screen.getByRole('button', { name: 'Kurulum komutunu oluştur' })).toBeDisabled()
      expect(createEnrollmentToken).not.toHaveBeenCalled()
      await issueCommand('Ofis')
      expect(createEnrollmentToken).toHaveBeenCalledTimes(1)
      expect(commandText()).toContain('powershell -NoProfile -ExecutionPolicy Bypass -File')
      expect(commandText()).toContain("-Token 'secret-key' -AgentName 'Ofis'")
      expect(screen.getByText('Bu bilgisayarda zaten yedekleme bilgisayarı programı kuruluysa komut çalışmaz; önce mevcut programı kaldırın.')).toBeVisible()
      expect(screen.getByRole('button', { name: 'Kurulum komutunu kopyala' })).toBeEnabled()
      expect(screen.getByText('Komutun çalıştırılması bekleniyor')).toBeVisible()
      expect(screen.getByText('Başka yollarla kur').closest('details')).not.toHaveAttribute('open')
    })

    it('offers Linux first when the visitor browses from Linux', async () => {
      vi.spyOn(window.navigator, 'userAgent', 'get').mockReturnValue(linuxBrowser)
      mount()
      expect(await screen.findByRole('combobox', { name: 'İşletim sistemi' })).toHaveValue('Linux')
      await issueCommand()
      expect(commandText()).toContain("sudo bash")
    })

    it('shows the live status, keeps the screen while the computer is only enrolled, and continues into the shared wizard once it is online', async () => {
      vi.mocked(getAgents).mockResolvedValueOnce([])
      mount()
      await issueCommand()
      vi.mocked(getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-a', expiresAt, state: 'Consumed', agentId: 'agent-a' })
      await advance(5_000)
      expect(screen.getByText('Kayıt tamamlandı')).toBeVisible()
      expect(screen.queryByRole('textbox', { name: 'Tek kullanımlık kurulum komutu' })).not.toBeInTheDocument()
      await advance(5_000)
      vi.mocked(getAgent).mockResolvedValue(detailOf('online'))
      vi.mocked(getAgents).mockResolvedValue([computer] as never)
      await advance(5_000)
      expect(await screen.findByRole('heading', { name: 'Neyi yedekleyeceğiz?' })).toBeVisible()
    })

    it('says in a plain sentence, not an error, that a long wait is still going on', async () => {
      mount()
      await issueCommand()
      expect(screen.queryByText(/Beklenenden uzun sürüyor/)).not.toBeInTheDocument()
      await advance(130_000)
      expect(screen.getByText(/Beklenenden uzun sürüyor/)).toBeVisible()
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    })

    it('says the key ran out in a sentence and offers a new command', async () => {
      mount()
      await issueCommand()
      vi.mocked(getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-a', expiresAt, state: 'Expired', agentId: null })
      await advance(5_000)
      expect(screen.getByText('Kayıt anahtarının süresi doldu')).toBeVisible()
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()
      vi.mocked(createEnrollmentToken).mockResolvedValue({ tokenId: 'token-b', token: 'second-key', expiresAt })
      vi.mocked(getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-b', expiresAt, state: 'Active', agentId: null })
      await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Yeni komut oluştur' })) })
      expect(commandText()).toContain("-Token 'second-key'")
    })

    it('offers the Windows setup wizard under "Başka yollarla kur" only when it is published', async () => {
      mount()
      await issueCommand()
      expect(screen.queryByRole('link', { name: 'Kurulum sihirbazını indir (.exe)' })).not.toBeInTheDocument()
      expect(screen.getByRole('link', { name: 'Kurulum scriptini indir' })).toHaveAttribute('href', 'https://backup.example/api/agent-dist/install.ps1')
      expect(screen.getByRole('link', { name: 'Windows zip paketini indir' })).toBeInTheDocument()
      expect(screen.getByRole('textbox', { name: 'Tek kullanımlık kayıt anahtarı' })).toHaveValue('secret-key')
    })

    it('shows the wizard link when it is published', async () => {
      vi.mocked(getAgentDistribution).mockResolvedValue({ ...distribution, packages: { ...distribution.packages, 'win-x64-setup': true } } as never)
      mount()
      await issueCommand()
      expect(screen.getByRole('link', { name: 'Kurulum sihirbazını indir (.exe)' })).toHaveAttribute('href', 'https://backup.example/api/agent-dist/packages/win-x64-setup')
    })

    it('explains instead of offering a command when no package is published for the system', async () => {
      vi.mocked(getAgentDistribution).mockResolvedValue({ ...distribution, packages: { ...distribution.packages, 'win-x64': false } } as never)
      mount()
      fireEvent.change(await screen.findByRole('textbox', { name: 'Bilgisayarın adı' }), { target: { value: 'Ofis' } })
      expect(await screen.findByRole('alert')).toHaveTextContent('Bu işletim sistemi için kurulum paketi yayımlanmamış.')
      expect(screen.getByRole('button', { name: 'Kurulum komutunu oluştur' })).toBeDisabled()
    })
  })

})

describe('plan access', () => {
  it('shows the no-plan notice instead of the wizard on a direct visit and starts nothing', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
    mount()
    expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
    expect(screen.queryByRole('radio', { name: /^Veritabanı/ })).not.toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
    expect(startJobRun).not.toHaveBeenCalled()
  })

  it('shows a loading notice, not the wizard, while the quota is pending', async () => {
    vi.mocked(getTenantStorageQuota).mockReturnValue(new Promise(() => {}))
    mount()
    expect(await screen.findByText('Plan bilgisi yükleniyor')).toBeVisible()
    expect(screen.queryByRole('radio', { name: /^Veritabanı/ })).not.toBeInTheDocument()
  })

  it('shows a failed quota request as an error, never as no plan', async () => {
    vi.mocked(getTenantStorageQuota).mockRejectedValue(new Error('down'))
    mount()
    expect(await screen.findByText('Plan bilgisi alınamadı')).toBeVisible()
    expect(screen.queryByText('Bu çalışma alanına plan atanmadı')).not.toBeInTheDocument()
    expect(screen.queryByRole('radio', { name: /^Veritabanı/ })).not.toBeInTheDocument()
  })

  it('shows the wizard right after a plan is assigned, without a reload', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
    const { client } = mount()
    await screen.findByText('Bu çalışma alanına plan atanmadı')
    vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
    await act(async () => { await client.invalidateQueries({ queryKey: ['tenant', 'tenant-a', 'storage-quota'] }) })
    expect(await screen.findByRole('radio', { name: /^Veritabanı/ })).toBeInTheDocument()
  })
  it.each([1023, 1024])('blocks the first backup flow below 1024 px (%i)', async (width) => {
    setViewportWidth(width)
    mount()
    if (width >= 1024) {
      expect(await screen.findByRole('radio', { name: /^Veritabanı/ })).toBeInTheDocument()
    } else {
      expect(await screen.findByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeVisible()
      expect(screen.queryByRole('radio', { name: /^Veritabanı/ })).not.toBeInTheDocument()
      expect(saveBackupJob).not.toHaveBeenCalled()
    }
    setViewportWidth(1440)
  })
})

describe('first-backup destination creation through the real dialog', () => {
  const next = () => fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
  const finishParts = () => { for (let i = 0; i < 5 && !screen.queryByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }); i++) next() }

  it('creates an SFTP destination in the modal and saves the first job with it selected', async () => {
    const user = userEvent.setup()
    const connection = dialogConnection('sftp')
    vi.mocked(getTenantProviders).mockResolvedValue({ items: dialogCatalog })
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), connection] })
    vi.mocked(createTenantConnection).mockResolvedValue(connection)
    vi.mocked(testTenantConnection).mockResolvedValue(passedTest(connection))
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next()
    await screen.findByRole('heading', { name: 'Yedek nereye yazılsın?' })
    fireEvent.click(screen.getByRole('button', { name: 'SFTP ekle' }))
    const dialog = await screen.findByRole('dialog')
    await user.type(within(dialog).getByLabelText('Sunucu adresi'), 'sftp.example.com')
    await user.type(within(dialog).getByLabelText('Kullanıcı adı'), 'backup')
    await user.type(within(dialog).getByLabelText('Sunucunun güvenlik parmak izi (SHA256)'), 'SHA256:trusted')
    await user.type(within(dialog).getByLabelText('Parola'), 'secret')
    await user.click(within(dialog).getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(createTenantConnection).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ providerType: 'sftp' }))
    expect(testTenantConnection).toHaveBeenCalledWith('tenant-a', 'conn-sftp')
    next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1].configuration.destinations).toEqual(expect.arrayContaining([expect.objectContaining({ storageProvider: 'sftp', storageConnectionId: 'conn-sftp', isPrimary: true })]))
    await waitFor(() => expect(vi.mocked(startJobRun).mock.calls.map(call => call[1])).toEqual(['job-Muhasebe']))
  })

  it('creates an S3 destination in the modal and saves the first job with it selected', async () => {
    const user = userEvent.setup()
    const connection = dialogConnection('s3')
    vi.mocked(getTenantProviders).mockResolvedValue({ items: dialogCatalog })
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), connection] })
    vi.mocked(createTenantConnection).mockResolvedValue(connection)
    vi.mocked(testTenantConnection).mockResolvedValue(passedTest(connection))
    mount()
    await pickDatabases(user)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'İlk yedek' } })
    next()
    await screen.findByRole('heading', { name: 'Yedek nereye yazılsın?' })
    fireEvent.click(screen.getByRole('button', { name: 'S3 ekle' }))
    const dialog = await screen.findByRole('dialog')
    await user.type(within(dialog).getByLabelText('HTTPS uç noktası'), 'https://s3.example.com')
    await user.type(within(dialog).getByLabelText('Kova'), 'backups')
    await user.type(within(dialog).getByLabelText('İmzalama bölgesi'), 'eu-west-1')
    await user.type(within(dialog).getByLabelText('Erişim anahtarı'), 'key')
    await user.type(within(dialog).getByLabelText('Gizli anahtar'), 'secret')
    await user.click(within(dialog).getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(createTenantConnection).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ providerType: 's3' }))
    expect(testTenantConnection).toHaveBeenCalledWith('tenant-a', 'conn-s3')
    next(); finishParts()
    await user.click(await screen.findByRole('button', { name: 'Yedeklemeyi oluştur ve ilk yedeği başlat' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1].configuration.destinations).toEqual(expect.arrayContaining([expect.objectContaining({ storageProvider: 's3', storageConnectionId: 'conn-s3', isPrimary: true })]))
    await waitFor(() => expect(vi.mocked(startJobRun).mock.calls.map(call => call[1])).toEqual(['job-Muhasebe']))
  })
})
