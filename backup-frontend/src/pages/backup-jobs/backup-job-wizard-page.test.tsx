import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, Link, Outlet, Route, RouterProvider } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import userEvent from '@testing-library/user-event'
import { BackupJobWizardPage } from './backup-job-wizard-page'
import { saveBackupJob } from '@/features/backup-jobs/api'
import { ApiError } from '@/lib/api/client'
import { createTenantConnection, getTenantConnections, getTenantProviders, testTenantConnection , getStorageFolders } from '@/features/storage-connections/api'
import { dialogCatalog, dialogConnection, passedTest } from '@/test/wizard-dialog-fixtures'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import { getAgents } from '@/features/agents/api'
import { axeViolations } from '@/test/axe'
import { changeLanguage } from '@/lib/i18n/runtime'
import { setViewport, setViewportWidth } from '@/test/viewport'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota, noPlanQuota } from '@/features/storage/test-data'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/agents/api', () => ({ getAgents: vi.fn().mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL Agent', operationalStatus: 'Online', platform: 'Windows', capabilities: [] }]) }))
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/backup-jobs/api', () => ({ saveBackupJob: vi.fn(), getBackupJobs: vi.fn(), startJobRun: vi.fn() }))
vi.mock('@/features/file-browsing/file-tree-picker', () => ({
  FileTreePicker: ({ reference, onReferenceChange, selectedPaths, onSelectedChange }: { reference: string; onReferenceChange: (value: string) => void; selectedPaths: readonly string[]; onSelectedChange: (paths: string[]) => void }) =>
    <div>
      <input aria-label="Dosya kaynağı referansı" value={reference} onChange={event => onReferenceChange(event.target.value)} />
      <textarea aria-label="Seçilen dosya ve klasörler" value={selectedPaths.join('\n')} onChange={event => onSelectedChange(event.target.value.split('\n').filter(Boolean))} />
    </div>,
}))
function makeRouter(route = '/tenants/tenant-a/backup-jobs/new', initialEntries = [route]) {
  return createMemoryRouter(createRoutesFromElements(<Route element={<><nav><Link to="/tenants/tenant-a/agents">Computers</Link></nav><Outlet /></>}>
    <Route path="/tenants/:tenantId/backup-jobs/new" element={<BackupJobWizardPage />} />
    <Route path="/tenants/:tenantId/backup-jobs" element={<p>Job listesi</p>} />
    <Route path="/tenants/:tenantId/agents" element={<p>Computer list</p>} />
  </Route>), { initialEntries })
}
function page(cache: QueryClient, route = '/tenants/tenant-a/backup-jobs/new') {
  return <QueryClientProvider client={cache}><RouterProvider router={makeRouter(route)} /></QueryClientProvider>
}
function renderPage(route?: string) {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  return { ...render(page(cache, route)), cache }
}
function renderPageWithRouter() {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const router = makeRouter()
  return { ...render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>), router }
}
async function submit() {
  await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
  fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
}
function finishParts() {
  for (let i = 0; i < 4 && !screen.queryByRole('button', { name: 'Kaydet' }); i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
}
const tab = (name: string) => screen.getByRole('tab', { name })
const next = (times = 1) => { for (let i = 0; i < times; i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' })) }
const goTo = (row: string) => fireEvent.click(screen.getByRole('button', { name: `Değiştir: ${row}` }))
async function reach(target: number) {
  const database = await screen.findByRole('radio', { name: /^Veritabanı/ })
  if (!(database as HTMLInputElement).checked) fireEvent.click(database)
  await screen.findByLabelText('İş adı')
  const manual = screen.queryByRole('button', { name: 'Elle yapılandır' })
  if (manual) fireEvent.click(manual)
  await fill(target)
}
async function startManual(agentId?: string) {
  fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
  if (agentId) {
    fireEvent.click(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' }))
    fireEvent.click(await screen.findByRole('option', { name: /SQL Agent/ }))
  }
  fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
}
async function revealName() {
  fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
  return screen.findByLabelText('İş adı')
}
async function pickComputer(label: RegExp) {
  fireEvent.click(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' }))
  fireEvent.click(await screen.findByRole('option', { name: label }))
}
it('has no axe violations on the source, storage and schedule steps', async () => {
  renderPage()
  await reach(0)
  expect(await axeViolations(document.body)).toEqual([])
  next()
  await screen.findByRole('combobox', { name: 'Depolama bağlantısı' })
  expect(await axeViolations(document.body)).toEqual([])
  next()
  expect(await axeViolations(document.body)).toEqual([])
  fireEvent.click(tab('Zamanlamalar'))
  await screen.findByRole('group', { name: 'Zamanlama türü' })
  expect(await axeViolations(document.body)).toEqual([])
  fireEvent.click(tab('Saklama ve koruma'))
  expect(await axeViolations(document.body)).toEqual([])
})
async function fill(target: number) {
  fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'ERP backup' } })
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
  fireEvent.change(screen.getByLabelText("SQL Server ana bilgisayarı / veritabanı sunucusu"), { target: { value: 'sql' } })
  fireEvent.change(screen.getByLabelText("Veritabanı"), { target: { value: 'ERP' } })
  next(target)
  if (target === 3) finishParts()
}
beforeEach(() => {
  vi.clearAllMocks()
  access.tenantId = 'tenant-a'
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] })
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(getStorageFolders).mockResolvedValue({ loginFolder: '/home/ali', currentFolder: '/', resolvedBaseDirectory: '/home/ali/backup-platform', truncated: false, entries: [] })
})
describe('iş formu', () => {
  const pinned = {
    enabled: true, overlapPolicy: 'Skip',
    plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: '0 2 * * *', timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, missedRunGraceSeconds: 1800 } }] },
    retryPolicy: { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 600, backoff: 'Exponential', jitter: 0.2 },
    retention: { enabled: true, keepForSeconds: 2592000, deleteGracePeriodSeconds: 86400 },
  }
  const sourceKinds = [
    ['SQL Server', () => undefined, { port: null, integratedSecurity: true, copyOnly: true, checksumPolicy: 'Required' }],
    ['PostgreSQL', () => {
      fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
      fireEvent.change(screen.getByLabelText('PostgreSQL ana bilgisayarı'), { target: { value: 'pg' } })
      fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'crm' } })
      fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'u' } })
      fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'p' } })
    }, { port: 5432, integratedSecurity: false, copyOnly: false, checksumPolicy: 'Preferred' }],
    ['file', () => {
      fireEvent.click(screen.getByRole('radio', { name: /Dosya ve klasörler/ }))
      fireEvent.change(screen.getByLabelText('Dosya kaynağı referansı'), { target: { value: 'documents' } })
      fireEvent.change(screen.getByLabelText('Seçilen dosya ve klasörler'), { target: { value: 'reports' } })
    }, { port: null, checksumPolicy: 'Required', files: { paths: ['reports'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' } }],
  ] as const
  it.each(sourceKinds)('creates a %s job with every pinned value sent explicitly', async (_kind, pick, source) => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(0)
    pick()
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!).toMatchObject({
      ...pinned,
      configuration: {
        ...source, encrypt: true, trustServerCertificate: false, compressionPolicy: 'Preferred', encryptionPolicy: 'Required', stagingReference: 'default', storagePrefix: '', requiredVerifiedReplicaCount: 1,
        destinations: [{ storageProvider: 'central', storageConnectionId: 'conn-central', storageExecutionLocation: 'Backend', isPrimary: true }],
      },
    })
  })
  it('localizes the protocol mismatch enum in the computer picker and review without translating its name', async () => {
    vi.mocked(getAgents).mockResolvedValueOnce([{
      agentId: 'agent-a', hostName: 'SQL Agent', status: 'Active', connectivity: 'online', operationalStatus: 'VersionMismatch',
      lastSeenAt: null, lastHeartbeatAt: null, lastConnectedAt: null, platform: 'Windows',
      agentVersion: '1', protocolVersion: '0', capabilityRevision: null, osDescription: null, runtimeVersion: null, enrolledAt: null, capabilitiesRevision: null, capabilitiesReportedAt: null, capabilities: [],
    }])
    renderPage()
    await startManual('agent-a')
    fireEvent.click(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' }))
    expect(await screen.findByRole('option', { name: /SQL Agent.*Protokol sürümü uyumsuz/ })).toBeInTheDocument()
    fireEvent.keyDown(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' }), { key: 'Escape' })
    await fill(3)
    expect(screen.getByText('SQL Agent · Protokol sürümü uyumsuz')).toBeInTheDocument()
    act(() => changeLanguage('en'))
    expect(screen.getByText('SQL Agent · Incompatible protocol version')).toBeInTheDocument()
    expect(screen.queryByText(/VersionMismatch/)).not.toBeInTheDocument()
  })

  it('saves the file paths of a file source; include, exclude and symlink settings are not offered', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(0)
    fireEvent.click(screen.getByRole('radio', { name: /Dosya ve klasörler/ }))
    expect(screen.queryByLabelText('Veritabanı parolası')).not.toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('Dosya kaynağı referansı'), { target: { value: 'documents' } })
    fireEvent.change(screen.getByLabelText('Seçilen dosya ve klasörler'), { target: { value: '../outside' } })
    next()
    expect(screen.getByRole('alert')).toHaveTextContent('1–256 geçerli göreli yol girin.')
    fireEvent.change(screen.getByLabelText('Seçilen dosya ve klasörler'), { target: { value: 'reports\nnotes.txt' } })
    for (const label of ['Dahil edilecekler', 'Hariç tutulacaklar', 'Sembolik link politikası']) expect(screen.queryByLabelText(label)).not.toBeInTheDocument()
    next(2)
    finishParts()
    expect(screen.getByText(/documents/)).toBeInTheDocument()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration).toMatchObject({
      engine: 'file-system', host: 'localhost', port: null, database: 'documents', integratedSecurity: true,
      databaseCredentialReference: null, databaseLogin: null, copyOnly: true,
      files: { paths: ['reports', 'notes.txt'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' },
    })
  })
  it('gives the database fields back when switching from a file source to the database engine again; file-only configuration is not sent', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(0)
    fireEvent.click(screen.getByRole('radio', { name: /Dosya ve klasörler/ }))
    fireEvent.change(screen.getByLabelText('Dosya kaynağı referansı'), { target: { value: 'documents' } })
    fireEvent.click(screen.getByRole('radio', { name: /Veritabanı/ }))
    fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
    expect(screen.getByLabelText('SQL Server ana bilgisayarı / veritabanı sunucusu')).toHaveValue('sql')
    expect(screen.getByLabelText('Veritabanı')).toHaveValue('ERP')
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration).toMatchObject({ engine: 'mssql', host: 'sql', database: 'ERP', files: null })
  })
  it('keeps what was typed for each engine when switching engines back and forth', async () => {
    renderPage()
    await reach(0)
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    expect(screen.getByLabelText('PostgreSQL ana bilgisayarı')).toHaveValue('')
    fireEvent.change(screen.getByLabelText('PostgreSQL ana bilgisayarı'), { target: { value: 'pg' } })
    fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'u' } })
    fireEvent.click(screen.getByRole('radio', { name: 'Microsoft SQL Server' }))
    expect(screen.getByLabelText('SQL Server ana bilgisayarı / veritabanı sunucusu')).toHaveValue('sql')
    expect(screen.queryByLabelText('Veritabanı kullanıcı adı')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    expect(screen.getByLabelText('PostgreSQL ana bilgisayarı')).toHaveValue('pg')
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toHaveValue('u')
  })
  it('sends a password-authenticated PostgreSQL job on its default port, with byte-safe names', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(0)
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    fireEvent.change(screen.getByLabelText("PostgreSQL ana bilgisayarı"), { target: { value: 'pg-host' } })
    fireEvent.change(screen.getByLabelText("Veritabanı"), { target: { value: '数'.repeat(22) } })
    fireEvent.change(screen.getByLabelText("Veritabanı kullanıcı adı"), { target: { value: 'pg_user' } })
    fireEvent.change(screen.getByLabelText("Veritabanı parolası"), { target: { value: 'pg-secret' } })
    next()
    expect(screen.getByLabelText("Veritabanı")).toHaveAttribute('aria-invalid', 'true')
    expect(saveBackupJob).not.toHaveBeenCalled()
    fireEvent.change(screen.getByLabelText("Veritabanı"), { target: { value: '数'.repeat(21) } })
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration).toMatchObject({
      engine: 'postgres', port: 5432, integratedSecurity: false, databaseLogin: { userName: 'pg_user', password: 'pg-secret' },
      database: '数'.repeat(21), copyOnly: false, checksumPolicy: 'Preferred',
    })
  })
  it('PostgreSQL kimlik doğrulamasında kullanıcı adı ve parola girilmeden Kaynak adımından ilerlemez', async () => {
    renderPage()
    await reach(0)
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    fireEvent.change(screen.getByLabelText('PostgreSQL ana bilgisayarı'), { target: { value: 'pg' } })
    fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'crm' } })
    next()
    expect(screen.getByLabelText("Veritabanı kullanıcı adı")).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByLabelText("Veritabanı parolası")).toHaveAttribute('aria-invalid', 'true')
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  it('routes each server field error to the step that shows it, one button per step', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400, { errors: { name: ['x'], agentId: ['x'], 'retention.keepForSeconds': ['x'], 'configuration.unknown': ['x'] } }))
    renderPage()
    await reach(3)
    await submit()
    await screen.findByRole('button', { name: 'Adıma git - Kaynak' })
    expect(screen.getAllByRole('button', { name: /^Adıma git/ }).map(button => button.getAttribute('aria-label'))).toEqual(['Adıma git - Kaynak', 'Adıma git - Zamanlama ve Koruma'])
    fireEvent.click(screen.getByRole('button', { name: 'Adıma git - Zamanlama ve Koruma' }))
    fireEvent.click(tab('Saklama ve koruma'))
    expect(screen.getByRole('button', { name: '30 gün' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Adıma git - Kaynak' }))
    expect(document.getElementById('name-error')).toHaveTextContent(/.+/)
  })
  it('adım doğrulaması eksik zorunlu alanlarda İleri düğmesini engeller', async () => {
    renderPage()
    await startManual()
    next()
    expect(screen.getByLabelText('İş adı')).toHaveAttribute('aria-invalid', 'true')
    expect(document.getElementById('name-error')).toHaveTextContent(/.+/)
    expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent')
    expect(document.getElementById('configuration.host-error')).toHaveTextContent(/.+/)
    expect(document.getElementById('configuration.database-error')).toHaveTextContent(/.+/)
    expect(screen.queryByLabelText('Depolama bağlantısı')).not.toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
    await fill(1)
    expect(screen.getByLabelText('Depolama bağlantısı')).toBeInTheDocument()
  })
  it('ara adımda Enter sonraki adıma ilerler; kaydetme isteği göndermez', async () => {
    renderPage()
    await reach(0)
    await userEvent.click(screen.getByLabelText('İş adı'))
    await userEvent.keyboard('{Enter}')
    expect(screen.getByLabelText('Depolama bağlantısı')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kaydet' })).not.toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  async function choose(label: string, option: string | RegExp) {
    const picker = screen.getByLabelText(label)
    fireEvent.change(picker, { target: { value: '' } })
    fireEvent.click(await within(document.getElementById(`${picker.id}-list`)!).findByRole('option', { name: option }))
  }
  it('Managed Storage kullanılamıyorsa yeni iş tek bir birincil local hedefle ve varsayılan bağlantı (null) ile gönderilir', async () => {
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged({ availability: 'Planned' })] })
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(1)
    const select = screen.getByLabelText('Depolama bağlantısı')
    await waitFor(() => expect(select).toBeEnabled())
    expect(select).toHaveValue('Yerel disk')
    fireEvent.click(select)
    expect(await screen.findByRole('option', { name: /Yerel disk.*Kullanılabilir/ })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: 'Yerel disk · Yerel yedekleme bilgisayarı diski · Kullanılabilir' })).not.toBeInTheDocument()
    fireEvent.keyDown(select, { key: 'Escape' })
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    const configuration = vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration
    expect(configuration.destinations).toEqual([{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }])
    expect(configuration.requiredVerifiedReplicaCount).toBe(1)
    expect(configuration).not.toHaveProperty('storageProvider')
    expect(configuration).not.toHaveProperty('storageConnectionId')
    expect(configuration).not.toHaveProperty('storageExecutionLocation')
  })
  it('varsayılan hedef devre dışıysa yeni iş kaydında varsayılan seçimi engeli aşamaz', async () => {
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection({ enabled: false }), makeManaged()] })
    renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText("Depolama sağlayıcısı")).toHaveValue('Merkezi depolama'))
    await choose('Depolama sağlayıcısı', /Yerel/)
    expect(await screen.findByText(/Yeni iş veya yeni hedef/)).toHaveTextContent('varsayılan seçimi bu engeli aşmaz')
    const connection = screen.getByLabelText('Depolama bağlantısı')
    fireEvent.click(connection)
    expect(await screen.findByRole('option', { name: /Yerel disk.*Devre dışı/ })).toBeInTheDocument()
    fireEvent.keyDown(connection, { key: 'Escape' })
    next(2)
    finishParts()
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeDisabled()
    fireEvent.submit(screen.getByRole('button', { name: 'Kaydet' }).closest('form')!)
    expect(saveBackupJob).not.toHaveBeenCalled()
    goTo('Depolama')
    await choose('Depolama sağlayıcısı', /Merkezi/)
    next(2)
    finishParts()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration.destinations).toEqual([{ storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend', isPrimary: true }])
  })
  it('tüm bağlantıları sahiplik ve kullanılabilirlikle listeler; kilitli, kapalı, planlanan ve desteklenmeyen hedefleri seçtirmez', async () => {
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [
      makeConnection(), makeManaged(),
      makeConnection({ id: 'locked', name: 'Kilitli', administrativelyDisabled: true, isDefault: false }),
      makeConnection({ id: 'off', name: 'Kapalı', enabled: false, isDefault: false }),
      makeConnection({ id: 'planned', name: 'Planlanan', providerType: 'sftp', providerDisplayName: 'SFTP', availability: 'Planned', isDefault: false }),
      makeConnection({ id: 'unknown', name: 'Bilinmeyen', providerType: 'unsupported', isDefault: false }),
      makeConnection({ id: 'ownership', name: 'Uyumsuz sahiplik', providerType: 'central', isDefault: false }),
    ] })
    renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText("Depolama sağlayıcısı")).toHaveValue('Merkezi depolama'))
    await choose('Depolama sağlayıcısı', /Yerel/)
    const select = screen.getByLabelText('Depolama bağlantısı')
    await waitFor(() => expect(select).toBeEnabled())
    fireEvent.click(select)
    const list = document.getElementById(`${select.id}-list`)!
    expect(await within(list).findByRole('option', { name: /Yerel disk.*Kullanılabilir/ })).toBeInTheDocument()
    expect(within(list).queryByRole('option', { name: 'Yerel disk · Yerel yedekleme bilgisayarı diski · Kullanılabilir' })).not.toBeInTheDocument()
    for (const name of [/Kilitli.*Platform kilidi/, /Kapalı.*Devre dışı/]) expect(within(list).getByRole('option', { name })).toBeInTheDocument()
    expect(within(list).queryByRole('option', { name: /Planlanan|Bilinmeyen|Uyumsuz sahiplik/ })).not.toBeInTheDocument()
    fireEvent.click(within(list).getByRole('option', { name: /Kilitli/ }))
    expect(select).toHaveValue('Yerel disk')
    await choose('Depolama sağlayıcısı', /Merkezi/)
    fireEvent.click(select)
    const centralList = document.getElementById(`${select.id}-list`)!
    expect(await within(centralList).findByRole('option', { name: /Merkezi depolama.*Kullanılabilir/ })).toBeInTheDocument()
    const centralOption = within(centralList).getByRole('option', { name: /Merkezi depolama/ })
    expect(centralOption.querySelector('span.block')?.textContent).toBe('Merkezi depolama')
    expect(within(centralList).getAllByRole('option', { name: /Merkezi depolama/ })).toHaveLength(1)
    expect(within(centralList).getByRole('option', { name: /Uyumsuz sahiplik/ })).toBeInTheDocument()
    expect(within(centralList).queryByRole('option', { name: /Kilitli|Kapalı/ })).not.toBeInTheDocument()
  })
  it('seçilen gerçek kimliği, sağlayıcıyı ve uyumlu yürütme konumunu gönderir', async () => {
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged(), makeManaged({ id: 'conn-central-2', name: 'Ek merkezi', isDefault: false })] })
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    await choose('Depolama sağlayıcısı', /Merkezi/)
    await choose('Depolama bağlantısı', /Ek merkezi/)
    expect(screen.getByLabelText("Depolama sağlayıcısı")).toHaveValue('Merkezi depolama')
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration.destinations).toEqual([{ storageProvider: 'central', storageConnectionId: 'conn-central-2', storageExecutionLocation: 'Backend', isPrimary: true }])
    expect(vi.mocked(saveBackupJob).mock.calls[0]![0]!).toBe('tenant-a')
  })
  it.each(['storage_connection_disabled', 'storage_connection_unavailable'])('sonradan %s hatasında API durumunu yeniler; kimliği korur ve sahte başarı sunmaz', async code => {
    const extra = (overrides = {}) => makeManaged({ id: 'conn-central-2', name: 'Ek merkezi', isDefault: false, ...overrides })
    vi.mocked(getTenantConnections).mockResolvedValueOnce({ items: [makeConnection(), makeManaged(), extra()] }).mockResolvedValue({ items: [makeConnection(), makeManaged(), extra({ administrativelyDisabled: true })] })
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(409, { code, field: 'configuration.destinations[0].storageConnectionId' }))
    const { cache } = renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    await choose('Depolama sağlayıcısı', /Merkezi/)
    await choose('Depolama bağlantısı', /Ek merkezi/)
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(getTenantConnections).toHaveBeenCalledTimes(2))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeDisabled())
    goTo('Depolama')
    const select = screen.getByLabelText('Depolama bağlantısı')
    expect((select as HTMLInputElement).value).toContain('Ek merkezi')
    fireEvent.click(select)
    expect(await within(document.getElementById(`${select.id}-list`)!).findByRole('option', { name: /Ek merkezi/ })).toBeInTheDocument()
    fireEvent.keyDown(select, { key: 'Escape' })
    expect(document.getElementById('primary-storage-connection-error')).toHaveTextContent('Hedef depolama bağlantısı')
    expect(cache.getQueryData(['tenant', 'tenant-a', 'storage-connections', 'list'])).toEqual({ items: [makeConnection(), makeManaged(), extra({ administrativelyDisabled: true })] })
    expect(screen.getByRole('heading', { name: 'Yeni yedekleme işi' })).toBeInTheDocument()
    expect(saveBackupJob).toHaveBeenCalledTimes(1)
  })
  it('keeps everything entered when a new destination modal is closed by mistake, without leaving the wizard', async () => {
    const { router } = renderPageWithRouter()
    await reach(1)
    fireEvent.click(screen.getByRole('button', { name: 'SFTP ekle' }))
    fireEvent.keyDown(await screen.findByRole('dialog'), { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(router.state.location.pathname).toBe('/tenants/tenant-a/backup-jobs/new')
    next(2)
    finishParts()
    expect(screen.getByText('ERP backup')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni depolama ekle' })).not.toBeInTheDocument()
    expect(sessionStorage.length + localStorage.length).toBe(0)
  })
  it('liste isteği başarısızsa varsayılan sahte başarıya dönüşmez ve tekrar yüklenebilir', async () => {
    vi.mocked(getTenantConnections).mockRejectedValueOnce(new ApiError(503)).mockResolvedValue({ items: [makeConnection()] })
    renderPage()
    await reach(1)
    expect(await screen.findByRole('button', { name: 'Bağlantıları yeniden yükle' })).toBeInTheDocument()
    next(2)
    finishParts()
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Adıma git: Depolama (hedef sorunu)' }))
    fireEvent.click(screen.getByRole('button', { name: 'Bağlantıları yeniden yükle' }))
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    next(2)
    finishParts()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  it('tenant değişiminde yeni form anahtarı eski seçimi ve yerel alanları temizler', async () => {
    const { cache, rerender } = renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    await choose('Depolama sağlayıcısı', /Yerel/)
    access.tenantId = 'tenant-b'
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection({ tenantId: 'tenant-b', id: 'b-local', name: 'B Local' })] })
    vi.mocked(getTenantProviders).mockResolvedValue({ items: [catalog[0]!] })
    rerender(page(cache))
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
    expect(await screen.findByRole('radiogroup', { name: 'Yedek türü' })).toBeInTheDocument()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    expect((screen.getByLabelText('Depolama bağlantısı') as HTMLInputElement).value).toContain('B Local')
    fireEvent.click(screen.getByLabelText('Depolama bağlantısı'))
    expect(screen.queryByRole('option', { name: /Yönetilen Depolama/ })).not.toBeInTheDocument()
    expect(getTenantConnections).toHaveBeenLastCalledWith('tenant-b', expect.any(AbortSignal))
  })
})

describe('adım adım sihirbaz', () => {
  const labels = ['Kaynak', 'Depolama', 'Zamanlama ve Koruma', 'Özet ve onay']
  it.each([0, 1, 2, 3])('step %i shows its position among the four steps', async target => {
    renderPage()
    await reach(target)
    const items = within(screen.getByRole('navigation', { name: 'Adımlar' })).getAllByRole('listitem')
    expect(items).toHaveLength(4)
    items.forEach((item, index) => expect(item).toHaveTextContent(labels[index]!))
    expect(items.map(item => item.getAttribute('aria-current'))).toEqual(items.map((_, index) => index === target ? 'step' : null))
  })
  it('keeps the counter and the highlighted step in sync going back', async () => {
    renderPage()
    await reach(2)
    expect(screen.getByRole('heading', { name: 'Adım 3 / 4: Zamanlama ve Koruma' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Geri' }))
    expect(screen.getByRole('heading', { name: 'Adım 2 / 4: Depolama' })).toBeInTheDocument()
    const items = within(screen.getByRole('navigation', { name: 'Adımlar' })).getAllByRole('listitem')
    expect(items.map(item => item.getAttribute('aria-current'))).toEqual([null, 'step', null, null])
  })
  it('gives each schedule and protection question one heading, without a second section heading', async () => {
    renderPage()
    await reach(2)
    expect(screen.queryByRole('heading', { name: 'Zamanlama', level: 2 })).not.toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Koruma', level: 2 })).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Hangi yedekler alınsın?', level: 3 })).toBeInTheDocument()
    fireEvent.click(tab('Zamanlamalar'))
    expect(screen.getByRole('heading', { name: 'Yedek zamanlaması', level: 3 })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Yedekler ne kadar süre saklansın?', level: 3 })).not.toBeInTheDocument()
    fireEvent.click(tab('Saklama ve koruma'))
    expect(screen.getByRole('heading', { name: 'Yedekler ne kadar süre saklansın?', level: 3 })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Yedekler şifrelensin mi?', level: 3 })).toBeInTheDocument()
  })
  it('blocks a fractional required replica count before leaving storage', async () => {
    renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    fireEvent.change(screen.getByLabelText('Yeni kopya hedefi ekle'), { target: { value: 'default:central' } })
    const count = screen.getByLabelText('Gerekli doğrulanmış kopya sayısı')
    fireEvent.change(count, { target: { value: '1.5' } })
    next()
    expect(count).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByRole('alert')).toHaveTextContent('1 ile 2 arasında bir tam sayı girin.')
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  it('starts a new job from discovery: only the backup type first, then the name and computer, then the ranked choice', async () => {
    renderPage()
    expect(await screen.findByRole('radiogroup', { name: 'Yedek türü' })).toBeInTheDocument()
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('radio', { name: /^Veritabanı/ }))
    expect(await screen.findByLabelText('İş adı')).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: /Otomatik taramadan seç/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Elle yapılandır' })).toBeInTheDocument()
    expect(screen.queryByLabelText('Depolama bağlantısı')).not.toBeInTheDocument()
  })
  it('asks for the name, the computer and the source together on the manual path, and can go back to discovery', async () => {
    renderPage()
    await startManual()
    expect(screen.getByLabelText('Yedekleme bilgisayarı')).toBeInTheDocument()
    expect(screen.getByLabelText('Veritabanı')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Otomatik taramadan seç' }))
    expect(screen.getByLabelText('Yedekleme bilgisayarı')).toBeInTheDocument()
    expect(screen.queryByRole('radio', { name: 'PostgreSQL' })).not.toBeInTheDocument()
    expect(await screen.findByRole('button', { name: 'Elle yapılandır' })).toBeInTheDocument()
  })
  it('offers the certificate trust choice and SQL sign-in, but no job switch, on the manual source', async () => {
    renderPage()
    await startManual()
    for (const engine of ['Microsoft SQL Server', 'PostgreSQL']) {
      fireEvent.click(screen.getByRole('radio', { name: engine }))
      expect(screen.getByLabelText(/sertifika/i)).toBeInTheDocument()
      expect(screen.queryByLabelText('İş etkin')).not.toBeInTheDocument()
      expect(screen.getByLabelText(/Bağlantıyı şifrele/)).toBeChecked()
    }
  })
  it('shows the pinned settings nowhere in the wizard, with the manual source certificate choice only', async () => {
    renderPage()
    await reach(0)
    for (let step = 0; step < 7 && !screen.queryByRole('button', { name: 'Kaydet' }); step++) {
      for (const label of ['Cron ifadesi', /saniye\)/, /CHECKSUM/, /Kopya yedek/, /Sıkıştırma/, 'Geçici alan referansı', 'Hedef öneki (göreli anahtar)', /jitter|Rastgele gecikme/]) expect(screen.queryByLabelText(label)).not.toBeInTheDocument()
      expect(screen.queryByText('Teknik ayrıntılar')).not.toBeInTheDocument()
      next()
    }
  })
  it('announces the step position in the live summary, which follows what is entered', async () => {
    renderPage()
    await reach(1)
    const summary = within(screen.getByRole('complementary', { name: 'Canlı özet' }))
    expect(summary.getByText('Adım 2 / 4: Depolama')).toBeInTheDocument()
    expect(summary.getByText('ERP backup')).toBeInTheDocument()
    expect(summary.getByText(/Her gün 02:00/)).toBeInTheDocument()
    expect(summary.getByText('30 gün')).toBeInTheDocument()
    expect(summary.getByText('Açık')).toBeInTheDocument()
    next()
    fireEvent.click(tab('Saklama ve koruma'))
    fireEvent.click(screen.getByRole('button', { name: 'Hiç silinmesin' }))
    expect(within(screen.getByRole('complementary', { name: 'Canlı özet' })).getByText('Adım 3 / 4: Zamanlama ve Koruma')).toBeInTheDocument()
    expect(within(screen.getByRole('complementary', { name: 'Canlı özet' })).getByText('Hiç silinmesin')).toBeInTheDocument()
  })
  it('blocks the wizard on a narrow screen', async () => {
    setViewport(false)
    renderPage()
    expect(await screen.findByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
    expect(screen.queryByRole('complementary', { name: 'Canlı özet' })).not.toBeInTheDocument()
  })
  it('keeps typed data when the window shrinks below 1024 px and continues when it grows', async () => {
    setViewportWidth(1024)
    const view = renderPageWithRouter()
    await reach(0)
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'ERP backup' } })
    setViewportWidth(1023)
    await act(async () => { await view.router.navigate('/tenants/tenant-a/backup-jobs/new', { replace: true }) })
    expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
    expect(screen.getByLabelText('İş adı')).toHaveValue('ERP backup')
    expect(screen.getByLabelText('İş adı').closest('[hidden]')).not.toBeNull()
    setViewportWidth(1024)
    await act(async () => { await view.router.navigate('/tenants/tenant-a/backup-jobs/new', { replace: true }) })
    expect(screen.getByLabelText('İş adı')).toHaveValue('ERP backup')
    expect(screen.queryByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).not.toBeInTheDocument()
  })
  it('checks every step again before saving when an earlier step was emptied on the way back', async () => {
    renderPage()
    await reach(3)
    goTo('İş adı')
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: '' } })
    next(3)
    finishParts()
    expect(screen.getByLabelText('İş adı')).toHaveAttribute('aria-invalid', 'true')
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  it('schedules every day at 02:00 by default, toggles a day with the keyboard and disables the schedule when switched off', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(2)
    fireEvent.click(tab('Zamanlamalar'))
    const types = within(screen.getByRole('group', { name: 'Zamanlama türü' }))
    expect(types.getByRole('button', { name: 'Her gün' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByLabelText('Saat')).toHaveValue('02:00')
    expect(screen.queryByRole('group', { name: 'Günler' })).not.toBeInTheDocument()
    fireEvent.click(types.getByRole('button', { name: 'Seçili günler' }))
    const days = within(screen.getByRole('group', { name: 'Günler' }))
    expect(days.getAllByRole('button').map(button => button.textContent)).toEqual(['Pzt', 'Sal', 'Çar', 'Per', 'Cum', 'Cmt', 'Paz'])
    for (const button of days.getAllByRole('button')) expect(button).toHaveAttribute('aria-pressed', 'true')
    expect(screen.queryByLabelText('Cron ifadesi')).not.toBeInTheDocument()
    const monday = days.getByRole('button', { name: 'Pzt' })
    monday.focus()
    await userEvent.keyboard('[Space]')
    expect(monday).toHaveAttribute('aria-pressed', 'false')
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.plan?.entries[0]?.schedule.cronExpression).toBe('0 2 * * 2,3,4,5,6,0')
    fireEvent.click(await screen.findByRole('button', { name: 'Değiştir: Zamanlama' }))
    fireEvent.click(tab('Zamanlamalar'))
    fireEvent.click(screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' }))
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(2))
    expect(vi.mocked(saveBackupJob).mock.calls[1]![1]!.plan?.entries[0]?.schedule.enabled).toBe(false)
  })
  it('shows the next hourly run in local time', async () => {
    renderPage()
    await reach(2)
    fireEvent.click(tab('Zamanlamalar'))
    fireEvent.click(screen.getByRole('button', { name: 'Saat aralığıyla' }))
    expect(screen.getByLabelText('Başlangıç saati')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Her 6 saat' }))
    expect(screen.getByText(/Sonraki çalışma: .*/)).toBeInTheDocument()
  })
  it('keeps the wizard on the schedule step when selected days has no day', async () => {
    renderPage()
    await reach(2)
    fireEvent.click(tab('Zamanlamalar'))
    fireEvent.click(screen.getByRole('button', { name: 'Seçili günler' }))
    for (const button of within(screen.getByRole('group', { name: 'Günler' })).getAllByRole('button')) fireEvent.click(button)
    next(2)
    expect(screen.getByRole('button', { name: 'Seçili günler' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('alert')).toHaveTextContent('En az bir gün seçin.')
  })
  it('retention is one of 7, 14, 30 or 90 days or "Hiç silinmesin", 30 days by default, and never raw seconds', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(2)
    fireEvent.click(tab('Saklama ve koruma'))
    const choices = within(screen.getByRole('group', { name: 'Saklama süresi' }))
    expect(choices.getAllByRole('button').map(button => button.textContent)).toEqual(['7 gün', '14 gün', '30 gün', '90 gün', 'Hiç silinmesin'])
    expect(screen.getByRole('button', { name: '30 gün' })).toHaveAttribute('aria-pressed', 'true')
    fireEvent.click(screen.getByRole('button', { name: '90 gün' }))
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.retention).toMatchObject({ enabled: true, keepForSeconds: 7776000 })
    fireEvent.click(await screen.findByRole('button', { name: 'Değiştir: Saklama' }))
    fireEvent.click(tab('Saklama ve koruma'))
    fireEvent.click(screen.getByRole('button', { name: 'Hiç silinmesin' }))
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(2))
    expect(vi.mocked(saveBackupJob).mock.calls[1]![1]!.retention?.enabled).toBe(false)
  })
  it('encryption defaults to Açık with the recovery key link; turning it off sends Off', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(2)
    fireEvent.click(tab('Saklama ve koruma'))
    const choice = screen.getByRole('switch', { name: 'Şifreleme: Açık' })
    expect(choice).toBeChecked()
    expect(screen.getByRole('link', { name: 'Kurtarma anahtarı' })).toHaveAttribute('target', '_blank')
    expect(screen.getByRole('link', { name: 'Kurtarma anahtarı' })).toHaveAttribute('rel', 'noopener noreferrer')
    expect(screen.getByRole('link', { name: 'Kurtarma anahtarı' })).toHaveAttribute('href', '/tenants/tenant-a/settings/recovery-key')
    fireEvent.click(choice)
    expect(screen.getByRole('switch', { name: 'Şifreleme: Kapalı' })).not.toBeChecked()
    expect(screen.queryByRole('link', { name: 'Kurtarma anahtarı' })).not.toBeInTheDocument()
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration.encryptionPolicy).toBe('Off')
  })
  it('the storage step starts with one local destination; "Başka hedef ekle" opens more destinations and the copy count', async () => {
    vi.mocked(saveBackupJob).mockRejectedValue(new ApiError(400))
    renderPage()
    await reach(1)
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    const more = screen.getByText('Başka hedef ekle', { selector: 'summary' }).closest('details')!
    expect(more).not.toHaveAttribute('open')
    fireEvent.change(within(more).getByLabelText('Yeni kopya hedefi ekle'), { target: { value: 'default:central' } })
    fireEvent.change(within(more).getByLabelText('Gerekli doğrulanmış kopya sayısı'), { target: { value: '2' } })
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    const configuration = vi.mocked(saveBackupJob).mock.calls[0]![1]!.configuration
    expect(configuration.destinations).toHaveLength(2)
    expect(configuration.destinations).toEqual(expect.arrayContaining([expect.objectContaining({ storageProvider: 'central', storageConnectionId: null, isPrimary: false })]))
    expect(configuration.requiredVerifiedReplicaCount).toBe(2)
  })
  it('the last step summarises the job in plain words before anything is created and holds no technical values', async () => {
    renderPage()
    await reach(2)
    finishParts()
    expect(saveBackupJob).not.toHaveBeenCalled()
    expect(screen.getByText('ERP backup')).toBeInTheDocument()
    expect(screen.getByText(/Her gün 02:00/)).toBeInTheDocument()
    expect(screen.getByText('30 gün')).toBeInTheDocument()
    expect(screen.queryByText('0 2 * * *')).toBeNull()
    expect(screen.queryByRole('button', { name: 'Teknik ayrıntılar' })).toBeNull()
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeInTheDocument()
  })
  it('each summary row leads back to the step that owns it', async () => {
    renderPage()
    await reach(3)
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir: Zamanlama' }))
    fireEvent.click(tab('Zamanlamalar'))
    expect(within(screen.getByRole('group', { name: 'Zamanlama türü' })).getByRole('button', { name: 'Her gün' })).toHaveAttribute('aria-pressed', 'true')
    finishParts()
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir: Şifreleme' }))
    fireEvent.click(tab('Saklama ve koruma'))
    expect(screen.getByRole('switch', { name: /^Şifreleme:/ })).toBeInTheDocument()
    next()
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir: Bilgisayar' }))
    expect(screen.getByLabelText('Yedekleme bilgisayarı')).toBeInTheDocument()
  })
  it('reveals the source step one card at a time and moves focus with each reveal', async () => {
    renderPage()
    expect(await screen.findByRole('radiogroup', { name: 'Yedek türü' })).toBeInTheDocument()
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('radio', { name: /^Veritabanı/ }))
    expect(await screen.findByLabelText('İş adı')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Hangi veritabanını yedekleyeceğiz?' })).toHaveFocus())
    expect(screen.getByText('Hangi veritabanını yedekleyeceğiz?', { selector: 'p.sr-only' })).toBeInTheDocument()
  })
  it('preselects the only usable computer even when other computers are listed', async () => {
    vi.mocked(getAgents).mockResolvedValueOnce([
      { agentId: 'agent-a', hostName: 'Online', operationalStatus: 'Online', capabilities: [] },
      { agentId: 'agent-b', hostName: 'Offline', operationalStatus: 'Offline', capabilities: [] },
    ] as never)
    renderPage()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    expect(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('Online')
  })
  it('leaves the computer empty and the source closed when several computers are usable', async () => {
    vi.mocked(getAgents).mockResolvedValueOnce([
      { agentId: 'agent-a', hostName: 'A', operationalStatus: 'Online', capabilities: [] },
      { agentId: 'agent-b', hostName: 'B', operationalStatus: 'Online', capabilities: [] },
    ] as never)
    renderPage()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    expect(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('')
    expect(screen.queryByRole('heading', { name: 'Hangi veritabanını yedekleyeceğiz?' })).not.toBeInTheDocument()
  })
  it('resets the later cards when the backup type or the computer changes', async () => {
    vi.mocked(getAgents).mockResolvedValueOnce([
      { agentId: 'agent-a', hostName: 'Computer A', operationalStatus: 'Online', capabilities: [] },
      { agentId: 'agent-b', hostName: 'Computer B', operationalStatus: 'Online', capabilities: [] },
    ] as never)
    renderPage()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    await pickComputer(/Computer B/)
    fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
    fireEvent.change(await screen.findByLabelText('SQL Server ana bilgisayarı / veritabanı sunucusu'), { target: { value: 'sql' } })
    fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'ERP' } })
    await pickComputer(/Computer A/)
    expect(screen.getByLabelText('SQL Server ana bilgisayarı / veritabanı sunucusu')).toHaveValue('')
    expect(screen.getByLabelText('Veritabanı')).toHaveValue('')
    expect(screen.getByRole('heading', { name: 'Hangi veritabanını yedekleyeceğiz?' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('radio', { name: /Dosya ve klasörler/ }))
    expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('')
    expect(screen.queryByRole('heading', { name: 'Hangi dosya ve klasörleri yedekleyeceğiz?' })).not.toBeInTheDocument()
  })
  it('has no axe violations as the source step reveals', async () => {
    renderPage()
    expect(await axeViolations(document.body)).toEqual([])
    fireEvent.click(screen.getByRole('radio', { name: /^Veritabanı/ }))
    await screen.findByLabelText('İş adı')
    expect(await axeViolations(document.body)).toEqual([])
  })
  it('reveals the same cards in English', async () => {
    act(() => changeLanguage('en'))
    try {
      renderPage()
      expect(await screen.findByRole('heading', { name: 'What are we backing up?' })).toBeInTheDocument()
      fireEvent.click(screen.getByRole('radio', { name: /^Database/ }))
      expect(await screen.findByRole('heading', { name: 'Backup job and computer' })).toBeInTheDocument()
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Which database should we back up?' })).toBeInTheDocument())
    } finally {
      act(() => changeLanguage('tr'))
    }
  })
  it('picks the backup computer with the shared searchable picker', async () => {
    vi.mocked(getAgents).mockResolvedValueOnce([
      { agentId: 'agent-a', hostName: 'Agent A', operationalStatus: 'Online', capabilities: [] },
      { agentId: 'agent-b', hostName: 'Agent B', operationalStatus: 'Online', capabilities: [] },
    ] as never)
    renderPage()
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    const field = await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' })
    expect(field).toHaveValue('')
    fireEvent.click(field)
    fireEvent.click(await screen.findByRole('option', { name: /Agent B/ }))
    expect(field).toHaveValue('Agent B')
    expect(await screen.findByRole('heading', { name: 'Hangi veritabanını yedekleyeceğiz?' })).toBeInTheDocument()
  })

})
describe('kaydedilmemiş değişiklik uyarısı', () => {
  const unload = () => {
    const event = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(event)
    return event.defaultPrevented
  }
  it('does not warn before anything was entered and leaves without asking', async () => {
    renderPage()
    expect(unload()).toBe(false)
    fireEvent.click(await screen.findByRole('link', { name: 'Vazgeç' }))
    expect(await screen.findByText('Job listesi')).toBeInTheDocument()
  })
  it('warns the browser once data was entered in the wizard, and asks before cancelling', async () => {
    renderPage()
    fireEvent.change(await revealName(), { target: { value: 'Half done' } })
    expect(unload()).toBe(true)
    fireEvent.click(screen.getByRole('link', { name: 'Vazgeç' }))
    const dialog = await screen.findByRole('alertdialog', { name: 'Kaydedilmemiş değişiklikler atılsın mı?' })
    expect(screen.queryByText('Job listesi')).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Vazgeç' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(screen.getByLabelText('İş adı')).toHaveValue('Half done')
    fireEvent.click(screen.getByRole('link', { name: 'Vazgeç' }))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Değişiklikleri at' }))
    expect(await screen.findByText('Job listesi')).toBeInTheDocument()
  })
  it.each(['/tenants/tenant-a/backup-jobs/new'])('guards internal links from %s, retaining values on stay and resuming the requested destination on discard', async route => {
    renderPage(route)
    fireEvent.change(await revealName(), { target: { value: 'Keep this value' } })
    fireEvent.click(screen.getByRole('link', { name: 'Computers' }))
    let dialog = await screen.findByRole('alertdialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Vazgeç' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(screen.getByLabelText('İş adı')).toHaveValue('Keep this value')
    expect(unload()).toBe(true)
    fireEvent.click(screen.getByRole('link', { name: 'Computers' }))
    dialog = await screen.findByRole('alertdialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Değişiklikleri at' }))
    expect(await screen.findByText('Computer list')).toBeInTheDocument()
    expect(screen.queryByText('Job listesi')).toBeNull()
    expect(unload()).toBe(false)
    expect(saveBackupJob).not.toHaveBeenCalled()
  })
  it.each(['/tenants/tenant-a/backup-jobs/new'])('guards browser back from %s without replacing the pending history destination', async route => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const router = makeRouter(route, ['/tenants/tenant-a/agents', route])
    render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>)
    fireEvent.change(await revealName(), { target: { value: 'Keep on back' } })
    await act(async () => { await router.navigate(-1) })
    let dialog = await screen.findByRole('alertdialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Vazgeç' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(router.state.location.pathname).toBe(route)
    expect(screen.getByLabelText('İş adı')).toHaveValue('Keep on back')
    await act(async () => { await router.navigate(-1) })
    dialog = await screen.findByRole('alertdialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Değişiklikleri at' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull())
    expect(await screen.findByText('Computer list')).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/tenants/tenant-a/agents')
    await act(async () => { await router.navigate(1) })
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
  })
  it.each(['/tenants/tenant-a/backup-jobs/new'])('allows clean internal navigation from %s without confirmation', async route => {
    renderPage(route)
    expect(await screen.findByRole('radiogroup', { name: 'Yedek türü' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('link', { name: 'Computers' }))
    expect(await screen.findByText('Computer list')).toBeInTheDocument()
    expect(screen.queryByRole('alertdialog')).toBeNull()
  })
  it('clears the wizard guard on a successful create without asking to discard saved values', async () => {
    vi.mocked(saveBackupJob).mockResolvedValue({} as never)
    renderPage()
    await reach(3)
    expect(unload()).toBe(true)
    await submit()
    expect(await screen.findByText('Job listesi')).toBeInTheDocument()
    expect(screen.queryByRole('alertdialog')).toBeNull()
    expect(unload()).toBe(false)
  })
  it.each(['/tenants/tenant-a/backup-jobs/new'])('rearms the guard in a fresh form after saving from %s and returning', async route => {
    vi.mocked(saveBackupJob).mockResolvedValue({} as never)
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const router = makeRouter(route)
    render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>)
    await reach(3)
    await submit()
    expect(await screen.findByText('Job listesi')).toBeInTheDocument()
    await act(async () => { await router.navigate(-1) })
    expect(unload()).toBe(false)
    await revealName()
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'Unsaved after returning' } })
    expect(unload()).toBe(true)
    fireEvent.click(screen.getByRole('link', { name: 'Computers' }))
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
  })
})

describe('plan access', () => {
  it('shows the no-plan notice instead of the form on a direct visit', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
    renderPage()
    expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
  })

  it('shows a loading notice while the quota is pending', async () => {
    vi.mocked(getTenantStorageQuota).mockReturnValue(new Promise(() => {}))
    renderPage()
    expect(await screen.findByText('Plan bilgisi yükleniyor')).toBeVisible()
    expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument()
  })

  it('shows a failed quota request as an error, never as no plan', async () => {
    vi.mocked(getTenantStorageQuota).mockRejectedValue(new Error('down'))
    renderPage()
    expect(await screen.findByText('Plan bilgisi alınamadı')).toBeVisible()
    expect(screen.queryByText('Bu çalışma alanına plan atanmadı')).not.toBeInTheDocument()
  })
})

describe('destination creation through the real dialog', () => {
  it('creates an SFTP destination inside the wizard and saves the job with it selected', async () => {
    const user = userEvent.setup()
    const connection = dialogConnection('sftp')
    vi.mocked(getTenantProviders).mockResolvedValue({ items: dialogCatalog })
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged(), connection] })
    vi.mocked(createTenantConnection).mockResolvedValue(connection)
    vi.mocked(testTenantConnection).mockResolvedValue(passedTest(connection))
    vi.mocked(saveBackupJob).mockResolvedValue({ id: 'job-1' } as never)
    renderPage()
    await reach(1)
    fireEvent.click(screen.getByRole('button', { name: 'SFTP ekle' }))
    const dialog = await screen.findByRole('dialog')
    await user.type(within(dialog).getByLabelText('Sunucu adresi'), 'sftp.example.com')
    await user.type(within(dialog).getByLabelText('Kullanıcı adı'), 'backup')
    await user.type(within(dialog).getByLabelText('Sunucunun güvenlik parmak izi (SHA256)'), 'SHA256:trusted')
    await user.type(within(dialog).getByLabelText('Parola'), 'secret')
    await user.click(within(dialog).getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(createTenantConnection).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ providerType: 'sftp', configuration: expect.objectContaining({ host: 'sftp.example.com' }) }))
    expect(testTenantConnection).toHaveBeenCalledWith('tenant-a', 'conn-sftp')
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1].configuration.destinations).toEqual(expect.arrayContaining([expect.objectContaining({ storageProvider: 'sftp', storageConnectionId: 'conn-sftp', isPrimary: true })]))
  })

  it('creates an S3 destination inside the wizard and saves the job with it selected', async () => {
    const user = userEvent.setup()
    const connection = dialogConnection('s3')
    vi.mocked(getTenantProviders).mockResolvedValue({ items: dialogCatalog })
    vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged(), connection] })
    vi.mocked(createTenantConnection).mockResolvedValue(connection)
    vi.mocked(testTenantConnection).mockResolvedValue(passedTest(connection))
    vi.mocked(saveBackupJob).mockResolvedValue({ id: 'job-1' } as never)
    renderPage()
    await reach(1)
    fireEvent.click(screen.getByRole('button', { name: 'S3 ekle' }))
    const dialog = await screen.findByRole('dialog')
    await user.type(within(dialog).getByLabelText('HTTPS uç noktası'), 'https://s3.example.com')
    await user.type(within(dialog).getByLabelText('Kova'), 'backups')
    await user.type(within(dialog).getByLabelText('İmzalama bölgesi'), 'eu-west-1')
    await user.type(within(dialog).getByLabelText('Erişim anahtarı'), 'key')
    await user.type(within(dialog).getByLabelText('Gizli anahtar'), 'secret')
    await user.click(within(dialog).getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(createTenantConnection).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ providerType: 's3', configuration: expect.objectContaining({ bucket: 'backups' }) }))
    expect(testTenantConnection).toHaveBeenCalledWith('tenant-a', 'conn-s3')
    next(2)
    finishParts()
    await submit()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1].configuration.destinations).toEqual(expect.arrayContaining([expect.objectContaining({ storageProvider: 's3', storageConnectionId: 'conn-s3', isPrimary: true })]))
  })
})
