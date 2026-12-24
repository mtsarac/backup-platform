import userEvent from '@testing-library/user-event'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, Route, RouterProvider } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { getAgents } from '@/features/agents/api'
import { saveBackupJob } from '@/features/backup-jobs/api'
import { getDiscoveryAgents, getDiscoveryInstance, saveDiscoveryCredential, verifyDiscoveryInstance } from '@/features/discovery/api'
import { makeDatabase, makeDetail, makeStatus, supportedAgent } from '@/features/discovery/test-fixtures'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import { ApiError } from '@/lib/api/client'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'
import { setViewportWidth } from '@/test/viewport'
import { BackupJobWizardPage } from '@/pages/backup-jobs/backup-job-wizard-page'
import { InstanceDetailPage } from './instance-detail-page'
import { axeViolations } from '@/test/axe'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { name: 'Acme' } }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/discovery/api')
vi.mock('@/features/agents/api')
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/storage/api')

function mount() {
  const router = createMemoryRouter(createRoutesFromElements(<>
    <Route path="/tenants/:tenantId/discovery/instances/:instanceId" element={<InstanceDetailPage />} /><Route path="/tenants/:tenantId/backup-jobs/new" element={<BackupJobWizardPage />} /><Route path="/tenants/:tenantId/backup-jobs" element={<p>Saved jobs</p>} />
  </>), { initialEntries: ['/tenants/tenant-a/discovery/instances/inst-1'] })
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><RouterProvider router={router} /></QueryClientProvider>)
}
beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getAgents).mockResolvedValue([{ ...supportedAgent, connectivity: 'online' }] as never)
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
  vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail())
  vi.mocked(saveDiscoveryCredential).mockResolvedValue(makeDetail())
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(saveBackupJob).mockResolvedValue({} as never)
})

const trustTitle = 'Bu sunucunun sertifikasına yine de güven'

describe('instance detail page', () => {
  it('ignores requested scans of unrelated offline or revoked computers', async () => {
    vi.mocked(getAgents).mockResolvedValue([{ ...supportedAgent, connectivity: 'online' }, { ...supportedAgent, agentId: 'old', connectivity: 'offline' }] as never)
    vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus(), makeStatus({ agentId: 'old', scanState: 'Requested' }), makeStatus({ agentId: 'revoked', scanState: 'Requested' })] })
    mount()
    await screen.findByText('SQL Server (default)', { selector: 'h1' })
    expect(screen.queryByText('Tarama sürüyor')).not.toBeInTheDocument()
    expect(screen.queryByText('Doğrulanıyor…')).not.toBeInTheDocument()
  })
  it('does not claim no databases exist when credentials are required', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'CredentialsRequired', databases: [], credential: { bound: false, credentialReference: null, integratedSecurity: false, encrypt: true, trustServerCertificate: false } }))
    mount()
    expect(await screen.findByText(/Veritabanlarını listelemek için giriş bilgilerini girin/)).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Yedekleme işi oluştur/ })).not.toBeInTheDocument()
  })
  it('explains a login problem in one block and keeps the old list read-only', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
    mount()
    expect(await screen.findByText('Kimlik doğrulaması başarısız.')).toBeInTheDocument()
    expect(screen.getAllByText('Kimlik doğrulaması başarısız')).toHaveLength(1)
    expect(screen.queryByText(/eski bir aramadan kalmadır/)).not.toBeInTheDocument()
    expect(screen.getByText(/Giriş bilgilerini kontrol edip yeniden kaydedin/)).toBeInTheDocument()
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toBeVisible()
    expect(screen.getByRole('table')).toHaveTextContent('ERP')
    expect(screen.queryByLabelText('ERP seç')).not.toBeInTheDocument()
    expect(screen.queryByText(/henüz bağlanılamadığı için/)).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Yedekleme işi oluştur/ })).not.toBeInTheDocument()
  })
  it('shows the old list as "Son bilinen liste" without availability pills when the login does not work', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'Error', accessReasonCode: 'server_tls_unavailable' }))
    mount()
    expect(await screen.findByRole('heading', { name: 'Son bilinen liste' })).toBeInTheDocument()
    expect(screen.getByText('Veritabanları listelenemiyor; son başarılı aramadan kalan liste gösteriliyor.')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('ERP')
    expect(screen.queryByText('Yedeklenemez')).not.toBeInTheDocument()
    expect(screen.queryByText('Yedeklenebilir')).not.toBeInTheDocument()
    expect(screen.queryByRole('columnheader', { name: 'Yedeklenebilir mi?' })).not.toBeInTheDocument()
  })
  it('has no axe violations on the loaded page', async () => {
    mount()
    expect(await screen.findByRole('heading', { name: 'Veritabanları' })).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })
  it('keeps the normal list with its pills when the login works', async () => {
    mount()
    expect(await screen.findByRole('heading', { name: 'Veritabanları' })).toBeInTheDocument()
    expect(screen.queryByText(/Son bilinen liste/)).not.toBeInTheDocument()
    expect(screen.getAllByText('Yedeklenebilir').length).toBeGreaterThan(0)
  })
  describe('server certificate', () => {
        const untrusted = (patch = {}) => makeDetail({ access: 'Error', accessReasonCode: 'server_certificate_untrusted', credential: { bound: true, credentialReference: 'sql-main', integratedSecurity: false, encrypt: true, trustServerCertificate: false }, ...patch })
    it('has no trust box in the credential form, and keeps the stored trust when the login is saved', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(untrusted({ accessReasonCode: 'authentication_failed', access: 'AuthenticationFailed', credential: { bound: true, credentialReference: 'sql-main', integratedSecurity: false, encrypt: true, trustServerCertificate: true } }))
      mount()
      await screen.findByLabelText('Veritabanı kullanıcı adı')
      expect(screen.queryByRole('checkbox', { name: /Sunucu sertifikasına güven/ })).not.toBeInTheDocument()
      fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'sa' } })
      fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret123!' } })
      fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
      await waitFor(() => expect(saveDiscoveryCredential).toHaveBeenCalledWith('tenant-a', 'inst-1', expect.objectContaining({ trustServerCertificate: true })))
    })
    it('shows the closed step and the risk sentence for the certificate failure, with no checkbox anywhere', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(untrusted())
      mount()
      expect((await screen.findByText(trustTitle)).closest('details')).not.toHaveAttribute('open')
      expect(screen.getByText('Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.')).toBeInTheDocument()
      expect(screen.queryByRole('checkbox', { name: /sertifika/i })).not.toBeInTheDocument()
    })
    it.each(['connection_failed', 'unreachable', 'authentication_failed', 'invalid_configuration'])('shows nothing to trust for the general %s failure', async (accessReasonCode) => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(untrusted({ accessReasonCode }))
      mount()
      await screen.findByLabelText('Veritabanı kullanıcı adı')
      expect(screen.queryByText(trustTitle)).not.toBeInTheDocument()
      expect(screen.queryByText(/yalnızca kendi sunucunuz olduğundan eminseniz/)).not.toBeInTheDocument()
    })
    it('says the trust is permanent, binds the stored login with the trust on and scans again', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(untrusted())
      mount()
      fireEvent.click(await screen.findByText(trustTitle))
      expect(screen.getByText('Bu sunucunun sertifikası kalıcı olarak güvenilir sayılacak.')).toBeInTheDocument()
      fireEvent.click(screen.getByRole('button', { name: 'Güven ve yeniden dene' }))
      await waitFor(() => expect(saveDiscoveryCredential).toHaveBeenCalledWith('tenant-a', 'inst-1', { credentialReference: 'sql-main', databaseLogin: null, integratedSecurity: false, encrypt: true, trustServerCertificate: true }))
      await waitFor(() => expect(verifyDiscoveryInstance).toHaveBeenCalledWith('tenant-a', 'inst-1'))
    })
  })
  it('says the missing address once instead of on every database row', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ port: null }))
    mount()
    expect(await screen.findAllByText(/adresi bilinmediği için/)).toHaveLength(1)
    expect(screen.queryByLabelText('ERP seç')).not.toBeInTheDocument()
    expect(screen.queryByText(/henüz bağlanılamadığı için/)).not.toBeInTheDocument()
  })
  it('links back to the computer and keeps per-database lines out of the technical details', async () => {
    mount()
    expect(await screen.findByRole('link', { name: 'SQL Agent' })).toHaveAttribute('href', '/tenants/tenant-a/agents/agent-a')
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).queryByText('ERP')).not.toBeInTheDocument()
  })
  it('prefills the ticket 10 wizard and creates only the picked databases after confirmation', async () => {
    mount()
    expect(await screen.findByLabelText('ERP seç')).toBeEnabled()
    expect(screen.getByLabelText('master seç')).toBeDisabled()
    expect(screen.getByLabelText('Covered seç')).toBeDisabled()
    expect(screen.getByText('Sistem veritabanı; yedeklenmez.')).toBeInTheDocument()
    expect(screen.getByText('Zaten bir yedekleme işi koruyor.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Covered job' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-9')
    expect(screen.getByRole('button', { name: /Yedekleme işi oluştur/ })).toBeDisabled()
    fireEvent.click(screen.getByLabelText('ERP seç'))
    fireEvent.click(screen.getByLabelText('CRM seç'))
    fireEvent.click(screen.getByRole('button', { name: /Yedekleme işi oluştur/ }))
    fireEvent.change(await screen.findByLabelText('İş adı'), { target: { value: 'Finance' } })
    expect(await screen.findByRole('heading', { name: 'Seçilen kaynak' })).toBeInTheDocument()
    expect(screen.getByText('ERP, CRM')).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent')
    for (let i = 0; i < 6 && !screen.queryByRole('button', { name: 'Kaydet' }); i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
    expect(saveBackupJob).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(2))
    const jobs = vi.mocked(saveBackupJob).mock.calls.map(call => call[1])
    expect(jobs.map(job => job.configuration.database)).toEqual(['ERP', 'CRM'])
    expect(jobs[0]).toMatchObject({ agentId: 'agent-a', configuration: { host: 'localhost', port: 1433, engine: 'mssql', databaseCredentialReference: 'sql-main' } })
    expect(await screen.findByText('Saved jobs')).toBeInTheDocument()
  })
  it('keeps other unbackupable rows unselectable with a reason each', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ databases: [makeDatabase({ name: 'Offline', state: 'Offline' }), makeDatabase({ name: 'Unsupported', fullBackup: 'Unsupported', fullBackupReasonCode: 'unknown_code' }), makeDatabase({ name: 'Missing', presence: 'Missing' })] }))
    mount()
    for (const name of ['Offline', 'Unsupported', 'Missing']) expect(await screen.findByLabelText(`${name} seç`)).toBeDisabled()
    expect(screen.getByText('Veritabanı çevrimiçi değil.')).toBeInTheDocument()
    expect(screen.getByText('Bu veritabanı tam yedeği desteklemiyor.')).toBeInTheDocument()
    expect(screen.getByText('Son aramada bulunamadı.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Yedekleme işi oluştur/ })).toBeDisabled()
  })
  it('keeps identifiers, versions and raw reasons collapsed and copyable', async () => {
    mount()
    const trigger = await screen.findByRole('button', { name: 'Teknik ayrıntılar' })
    expect(screen.queryByText('inst-1')).not.toBeInTheDocument()
    await userEvent.click(trigger)
    const details = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText('inst-1')).toBeInTheDocument()
    expect(details.getByText('16.0')).toBeInTheDocument()
    expect(details.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })
  it('asks for credentials without revealing a stored password', async () => {
    mount()
    fireEvent.click(await screen.findByText('Giriş bilgilerini değiştir'))
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toHaveValue('')
    expect(screen.getByLabelText('Veritabanı parolası')).toHaveValue('')
    expect(screen.queryByRole('button', { name: 'Bağlantıyı doğrula' })).not.toBeInTheDocument()
  })
  it('saves the typed credentials, verifies the connection by itself and keeps the typed values so a wrong character can be fixed', async () => {
    vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus())
    mount()
    fireEvent.click(await screen.findByText('Giriş bilgilerini değiştir'))
    fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'sa' } })
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret123!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
    await waitFor(() => expect(saveDiscoveryCredential).toHaveBeenCalledWith('tenant-a', 'inst-1', {
      credentialReference: 'sql-main', databaseLogin: { userName: 'sa', password: 'Secret123!' }, integratedSecurity: false, encrypt: true, trustServerCertificate: true,
    }))
    await waitFor(() => expect(verifyDiscoveryInstance).toHaveBeenCalledWith('tenant-a', 'inst-1'))
    expect(screen.queryByText(/Doğrulama istendi/)).not.toBeInTheDocument()
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toHaveValue('sa')
    expect(screen.getByLabelText('Veritabanı parolası')).toHaveValue('Secret123!')
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret124!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
    await waitFor(() => expect(saveDiscoveryCredential).toHaveBeenCalledTimes(2))
    await waitFor(() => expect(verifyDiscoveryInstance).toHaveBeenCalledTimes(2))
  })
  it('does not verify when saving the credentials failed, and keeps what was typed', async () => {
    vi.mocked(saveDiscoveryCredential).mockRejectedValue(new ApiError(500, { error: 'internal' }))
    mount()
    fireEvent.click(await screen.findByText('Giriş bilgilerini değiştir'))
    fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'sa' } })
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret123!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
    await waitFor(() => expect(saveDiscoveryCredential).toHaveBeenCalled())
    expect(verifyDiscoveryInstance).not.toHaveBeenCalled()
    expect(await screen.findByLabelText('Veritabanı parolası')).toHaveValue('Secret123!')
  })
  it('shows a failed save in the single notice block at the top, not next to the form', async () => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
    vi.mocked(saveDiscoveryCredential).mockRejectedValue(new ApiError(500, { error: 'internal' }))
    mount()
    fireEvent.change(await screen.findByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'sa' } })
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret123!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
    const notices = await screen.findByRole('region', { name: 'Uyarılar' })
    expect(within(notices).getAllByRole('alert').length).toBeGreaterThan(0)
    expect(within(notices).getByText(/Giriş bilgilerini kontrol edip yeniden kaydedin/)).toBeInTheDocument()
    const form = screen.getByLabelText('Veritabanı parolası').closest('form')!
    expect(within(form).queryByRole('alert')).not.toBeInTheDocument()
  })
  describe('verifying the login', () => {
    const fill = async () => {
      fireEvent.change(await screen.findByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'sa' } })
      fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'Secret123!' } })
      fireEvent.click(screen.getByRole('button', { name: 'Kaydet ve doğrula' }))
    }
    it('shows a live "Doğrulanıyor…" with its time note while the computer verifies, never the old grey "Doğrulama istendi" text, and drops it when the result is in', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus({ scanState: 'Requested' }))
      mount()
      await screen.findByLabelText('Veritabanı kullanıcı adı')
      vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus({ scanState: 'Requested' })] })
      await fill()
      const status = (await screen.findByText('En fazla 30 saniye sürebilir.')).closest('[role=status]') as HTMLElement
      expect(within(status).getByText('Doğrulanıyor…')).toBeInTheDocument()
      expect(screen.queryByText(/Doğrulama istendi/)).not.toBeInTheDocument()
      vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail())
      await waitFor(() => expect(screen.queryByText('Doğrulanıyor…')).not.toBeInTheDocument(), { timeout: 8000 })
      expect(screen.queryByText(/Doğrulama istendi/)).not.toBeInTheDocument()
    }, 15000)
    it('does not show the previous failure above "Doğrulanıyor…"', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus({ scanState: 'Requested' }))
      mount()
      expect(await screen.findByText(/Giriş bilgilerini kontrol edip yeniden kaydedin/)).toBeInTheDocument()
      vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus({ scanState: 'Requested' })] })
      await fill()
      await screen.findByText('En fazla 30 saniye sürebilir.')
      expect(screen.queryByText(/Giriş bilgilerini kontrol edip yeniden kaydedin/)).not.toBeInTheDocument()
      expect(screen.queryByRole('region', { name: 'Uyarılar' })).not.toBeInTheDocument()
    })
    it('replaces the old status pill with a neutral "Doğrulanıyor…" pill while it verifies', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus({ scanState: 'Requested' }))
      mount()
      expect(await screen.findByText('Kimlik doğrulaması başarısız', { selector: '[data-slot=page-meta] *' })).toBeInTheDocument()
      vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus({ scanState: 'Requested' })] })
      await fill()
      await screen.findByText('En fazla 30 saniye sürebilir.')
      expect(screen.getAllByText('Doğrulanıyor…')).toHaveLength(2)
      expect(screen.queryByText('Kimlik doğrulaması başarısız')).not.toBeInTheDocument()
    })
    it('shows a neutral notice, not the red rate-limit error, when the verification is already requested', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      vi.mocked(verifyDiscoveryInstance).mockRejectedValue(new ApiError(429, { error: 'rescan_too_soon' }))
      mount()
      await fill()
      expect(await screen.findByText('Doğrulama zaten isteniyor…')).toBeInTheDocument()
      expect(screen.queryByText(/Az önce tarama istendi/)).not.toBeInTheDocument()
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    })
    it('keeps the login form reachable as a closed section after the login worked, with the typed values still in it', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus())
      mount()
      expect(screen.queryByText('Giriş bilgilerini değiştir')).not.toBeInTheDocument()
      await fill()
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail())
      const summary = await screen.findByText('Giriş bilgilerini değiştir', { selector: 'summary' })
      const section = summary.closest('details')!
      expect(section).not.toHaveAttribute('open')
      expect(within(section).getByLabelText('Veritabanı kullanıcı adı')).toHaveValue('sa')
      expect(within(section).getByLabelText('Veritabanı parolası')).toHaveValue('Secret123!')
      await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
      expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).queryByLabelText('Veritabanı kullanıcı adı')).not.toBeInTheDocument()
      fireEvent.click(summary)
      expect(within(section).getByRole('button', { name: 'Kaydet ve doğrula' })).toBeVisible()
    })
  })
  describe('warnings block', () => {
    it('has no "Uyarılar" heading when there is nothing to warn about', async () => {
      mount()
      await screen.findByText('Giriş bilgilerini değiştir')
      expect(screen.queryByRole('heading', { name: 'Uyarılar' })).not.toBeInTheDocument()
      expect(screen.queryByRole('region', { name: 'Uyarılar' })).not.toBeInTheDocument()
    })
    it('has a visible "Uyarılar" heading that names the block when there is something to say', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))
      mount()
      const heading = await screen.findByRole('heading', { name: 'Uyarılar' })
      expect(heading).toBeVisible()
      expect(within(screen.getByRole('region', { name: 'Uyarılar' })).getByText('Kimlik doğrulaması başarısız.')).toBeInTheDocument()
    })
  })
  describe('PostgreSQL server without TLS', () => {
    const noTls = () => makeDetail({ engine: 'postgres', access: 'Error', accessReasonCode: 'server_tls_unavailable' })
    it('says what is wrong in the badge and in one sentence, with no login hint and no button that turns the encryption off', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(noTls())
      mount()
      expect(await screen.findByText('Sunucu şifreli bağlantıyı desteklemiyor. Sunucuya TLS ekleyin ya da "Bağlantıyı şifrele"yi kapatın (parolanız ağda açık gidebilir).')).toBeInTheDocument()
      expect(screen.getByText('Şifreli bağlantı yok')).toBeInTheDocument()
      expect(screen.queryByText('Hata')).not.toBeInTheDocument()
      expect(screen.queryByText(/Giriş bilgilerini kontrol edip yeniden kaydedin/)).not.toBeInTheDocument()
      const notices = screen.getByRole('region', { name: 'Uyarılar' })
      expect(within(notices).queryByRole('button', { name: /Yeniden dene|Bilgileri düzelt|şifrele/i })).not.toBeInTheDocument()
      expect(screen.queryByText(trustTitle)).not.toBeInTheDocument()
    })
    it('keeps the raw code in the collapsed technical details', async () => {
      vi.mocked(getDiscoveryInstance).mockResolvedValue(noTls())
      mount()
      const notices = await screen.findByRole('region', { name: 'Uyarılar' })
      expect(within(notices).queryByText('server_tls_unavailable')).not.toBeInTheDocument()
      await userEvent.click(within(notices).getByRole('button', { name: 'Teknik ayrıntılar' }))
      expect(within(within(notices).getByRole('region', { name: 'Teknik ayrıntılar' })).getByText('server_tls_unavailable')).toBeInTheDocument()
    })
  })
})

afterEach(() => setViewportWidth(1440))

describe('desktop-only credential actions', () => {
  it.each([1023, 1024])('offers the credential save only from 1024 px (%i)', async (width) => {
    vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'CredentialsRequired' }))
    setViewportWidth(width)
    mount()
    const save = await screen.findByRole('button', { name: 'Kaydet ve doğrula' })
    if (width >= 1024) {
      expect(save).toBeEnabled()
    } else {
      expect(save).toBeDisabled()
      fireEvent.click(save)
      expect(saveDiscoveryCredential).not.toHaveBeenCalled()
      expect(verifyDiscoveryInstance).not.toHaveBeenCalled()
    }
  })
})
