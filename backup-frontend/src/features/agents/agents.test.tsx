/// <reference lib="es2024.promise" />
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { render } from '@/test/render'
import { searchFor } from '@/test/search'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import type { ReactNode } from 'react'
import { ClientsPage } from '@/pages/clients/clients-page'
import { ClientDetailPage } from '@/pages/clients/client-detail-page'
import { AgentRegisterPage } from '@/pages/clients/agent-register-page'
import { AddAgentDialog } from './add-agent-dialog'
import type { AgentDetail, CreatedEnrollmentToken } from './types'
import * as api from './api'
import * as jobsApi from '@/features/backup-jobs/api'
import { useBackupJobs } from '@/features/backup-jobs/hooks'
import { buildRow } from '@/features/dashboard/protection'
import * as discoveryApi from '@/features/discovery/api'
import { makeDatabase, makeDetail, makeInstance, supportedAgent } from '@/features/discovery/test-fixtures'
import { setViewport } from '@/test/viewport'

const tenancy = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Test' } }))
const jobStatusState = vi.hoisted(() => ({ error: null as Error | null }))
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJobs: vi.fn() }))
vi.mock('@/pages/dashboard/use-protection', () => ({ useJobRows: (_tenantId: string, agentId?: string) => {
  const jobs = useBackupJobs()
  return { ...jobs, error: jobStatusState.error ?? jobs.error, core: [jobs], rows: (jobs.data ?? []).filter(job => !agentId || job.agentId === agentId).map(job => buildRow({ job: { ...job, configuration: job.configuration ?? { engine: 'mssql', database: 'test' } } as typeof job, days: [], hasSucceeded: false, offline: false })) }
} }))
vi.mock('@/features/discovery/api', () => ({ getDiscoveryAgents: vi.fn(), getDiscoveryInstances: vi.fn(), getDiscoveryInstance: vi.fn() }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => tenancy }))
vi.mock('./api', () => ({ getAgentDistribution: vi.fn(), getAgents: vi.fn(), getAgent: vi.fn(), revokeAgent: vi.fn(), getEnrollmentPolicy: vi.fn(), setEnrollmentPolicy: vi.fn(), getEnrollmentTokens: vi.fn(), getEnrollmentTokenStatus: vi.fn(), createEnrollmentToken: vi.fn(), revokeEnrollmentToken: vi.fn() }))

const agent: AgentDetail = {
  agentId: 'agent-a', hostName: 'SQL-01', platform: 'Windows', status: 'Active',
  connectivity: 'online', operationalStatus: 'Online', agentVersion: '1.2.0', protocolVersion: '1.0',
  lastSeenAt: '2026-10-06T12:00:00Z', lastHeartbeatAt: null, lastConnectedAt: null,
  capabilityRevision: '2', capabilities: [{ identifier: 'backup.mssql', support: 'Supported', version: '1.0' }],
  runtimeVersion: '.NET 10', osDescription: 'Windows Server', enrolledAt: '2026-10-01T10:00:00Z',
}

function mount(content: ReactNode, path = '/tenants/tenant-a/agents') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><Routes><Route path="/tenants/:tenantId/agents/:id" element={content} /><Route path="*" element={content} /></Routes></MemoryRouter></QueryClientProvider>)
  return { client, ...view }
}

beforeEach(() => {
  vi.resetAllMocks()
  jobStatusState.error = null
  vi.mocked(api.getAgentDistribution).mockResolvedValue({ serverUrl: 'https://backend.example:7443', packages: { 'win-x64': true, 'linux-x64': true, 'win-x64-setup': true } })
  Object.assign(tenancy, { tenantId: 'tenant-a' })
  vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([])
  vi.mocked(discoveryApi.getDiscoveryAgents).mockResolvedValue({ items: [] })
  vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [] })
  vi.mocked(api.getAgents).mockResolvedValue([agent])
  vi.mocked(api.getAgent).mockResolvedValue(agent)
  vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: true })
  vi.mocked(api.getEnrollmentTokens).mockResolvedValue([{ tokenId: 'token-a', createdAt: '2026-10-06T10:00:00Z', expiresAt: '2026-10-07T10:00:00Z', createdBy: 'internal-user-id' }])
  const expiresAt = new Date(Date.now() + 60 * 60_000).toISOString()
  vi.mocked(api.createEnrollmentToken).mockResolvedValue({ tokenId: 'token-b', token: 'secret-once-only', expiresAt })
  vi.mocked(api.getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-b', expiresAt, state: 'Active', agentId: null })
  vi.mocked(api.revokeAgent).mockResolvedValue(undefined)
  vi.mocked(api.revokeEnrollmentToken).mockResolvedValue(undefined)
  vi.mocked(api.setEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: false })
})

describe('Backup computers list', () => {
  it('leads with name, online state and last seen, and keeps platform, version, id and capabilities out of the list', async () => {
    const threeHoursAgo = new Date(Date.now() - 3 * 3_600_000).toISOString()
    vi.mocked(api.getAgents).mockResolvedValue([{ ...agent, lastSeenAt: threeHoursAgo }])
    mount(<ClientsPage />)
    expect(screen.getByRole('heading', { level: 1, name: 'Bilgisayarlar' })).toBeInTheDocument()
    const link = await screen.findByRole('link', { name: 'SQL-01' })
    expect(link).toHaveAttribute('href', '/tenants/tenant-a/agents/agent-a')
    const row = link.closest('tr')!
    expect(within(row).getByText('Çevrimiçi')).toBeInTheDocument()
    expect(within(row).getByText('3 saat önce')).toHaveAttribute('title', expect.stringContaining('2026'))
    for (const hidden of ['Windows', '1.2.0', 'agent-a', /yetenek/]) expect(within(row).queryByText(hidden)).not.toBeInTheDocument()
    expect(api.getAgents).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal), false)
  })

  it('hides revoked computers by default and asks the API for them only when the toggle is on', async () => {
    vi.mocked(api.getAgents).mockImplementation(async (_tenant, _signal, includeRevoked) => includeRevoked
      ? [agent, { ...agent, agentId: 'agent-r', hostName: 'Revoked host', status: 'Revoked', operationalStatus: 'Revoked' }]
      : [agent])
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'SQL-01' })
    expect(screen.queryByRole('link', { name: 'Revoked host' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('checkbox', { name: 'İptal edilenleri göster' }))
    expect(await screen.findByRole('link', { name: 'Revoked host' })).toBeInTheDocument()
    expect(api.getAgents).toHaveBeenLastCalledWith('tenant-a', expect.any(AbortSignal), true)
  })

  it('shows one status for a revoked computer, and lifecycle beside connectivity for a disabled one', async () => {
    vi.mocked(api.getAgents).mockResolvedValue([
      { ...agent, hostName: 'Revoked host', status: 'Revoked', operationalStatus: 'Revoked', connectivity: 'offline' },
      { ...agent, agentId: 'agent-b', hostName: 'Disabled host', status: 'Disabled', operationalStatus: 'Disabled', connectivity: 'online' },
    ])
    mount(<ClientsPage />)
    const revoked = (await screen.findByRole('link', { name: 'Revoked host' })).closest('tr')!
    expect(within(revoked).getByText('İptal edildi')).toBeInTheDocument()
    expect(within(revoked).queryByText('Çevrimdışı')).not.toBeInTheDocument()
    const disabled = screen.getByRole('link', { name: 'Disabled host' }).closest('tr')!
    expect(within(disabled).getByText('Devre dışı')).toBeInTheDocument()
    expect(within(disabled).getByText('Çevrimiçi')).toBeInTheDocument()
  })

  it('becomes cards on a phone with name, online state and last seen', async () => {
    setViewport(false)
    mount(<ClientsPage />)
    const card = (await screen.findByRole('link', { name: 'SQL-01' })).closest('li')!
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(within(card).getByText('Çevrimiçi')).toBeInTheDocument()
    expect(within(card).getByText('Son görülme')).toBeInTheDocument()
    expect(within(card).queryByText('Windows')).not.toBeInTheDocument()
  })

  it('filters by name and connection state', async () => {
    vi.mocked(api.getAgents).mockResolvedValue([agent, { ...agent, agentId: 'agent-b', hostName: 'Depo-PC', connectivity: 'offline' }])
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'Depo-PC' })
    searchFor(screen.getByRole('searchbox', { name: 'Bilgisayar ara' }), 'sql')
    expect(screen.queryByRole('link', { name: 'Depo-PC' })).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'SQL-01' })).toBeInTheDocument()
    searchFor(screen.getByRole('searchbox', { name: 'Bilgisayar ara' }), '')
    fireEvent.change(screen.getByRole('combobox', { name: 'Durum' }), { target: { value: 'offline' } })
    expect(screen.queryByRole('link', { name: 'SQL-01' })).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Depo-PC' })).toBeInTheDocument()
  })

  it('with no computers offers one primary action', async () => {
    vi.mocked(api.getAgents).mockResolvedValue([])
    mount(<ClientsPage />)
    await screen.findByText(/Henüz yedekleme bilgisayarı eklenmedi/)
    expect(screen.getAllByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).toHaveLength(1)
  })
})

describe('Backup computer page', () => {
  it('shows the databases found on this computer, with whether each can be backed up', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: supportedAgent.capabilities as AgentDetail['capabilities'] })
    vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [makeInstance(), makeInstance({ id: 'inst-2', displayName: 'Kilitli sunucu', access: 'CredentialsRequired' })] })
    vi.mocked(discoveryApi.getDiscoveryInstance).mockResolvedValue(makeDetail({ databases: [makeDatabase({ name: 'ERP' }), makeDatabase({ name: 'master', isSystem: true, fullBackup: 'Unsupported' })] }))
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' }))
    expect(await section.findByText('ERP')).toBeVisible()
    expect(section.getByText('master')).toBeVisible()
    expect(section.getByRole('link', { name: 'SQL Server (default)' })).toHaveAttribute('href', '/tenants/tenant-a/discovery/instances/inst-1')
    expect(section.getByRole('link', { name: 'Kilitli sunucu' })).toBeVisible()
    expect(discoveryApi.getDiscoveryInstances).toHaveBeenCalledWith('tenant-a', { agentId: 'agent-a' }, expect.any(AbortSignal))
    expect(discoveryApi.getDiscoveryInstance).not.toHaveBeenCalledWith('tenant-a', 'inst-2', expect.anything())
  })

  it('shows the databases of a server whose login fails as a muted last known list without availability pills', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: supportedAgent.capabilities as AgentDetail['capabilities'] })
    vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [makeInstance({ access: 'Error', accessReasonCode: 'server_tls_unavailable' })] })
    vi.mocked(discoveryApi.getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'Error', accessReasonCode: 'server_tls_unavailable', databases: [makeDatabase({ name: 'ERP' })] }))
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' }))
    expect(await section.findByText('ERP')).toBeVisible()
    expect(section.getByText('Son bilinen liste')).toBeVisible()
    expect(section.getByText('Veritabanları listelenemiyor; son başarılı aramadan kalan liste gösteriliyor.')).toBeVisible()
    expect(section.queryByText('Yedeklenemez')).not.toBeInTheDocument()
    expect(section.queryByText('Yedeklenebilir')).not.toBeInTheDocument()
  })

  it('keeps platform, versions, identifiers and lifecycle in collapsed, copyable technical details', async () => {
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    for (const value of ['agent-a', 'Windows', 'Windows Server', '1.2.0', '.NET 10']) expect(screen.queryByText(value)).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const dialog = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    for (const value of ['agent-a', 'Windows Server', '1.2.0', '.NET 10']) expect(dialog.getByText(value)).toBeVisible()
    expect(dialog.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })

  it('lists reported capabilities under technical details with separate supported, unsupported and unknown states', async () => {
    const capabilities = [
      { identifier: 'mssql.backup.full', support: 'Supported', metadata: { scope: 'agent' } },
      { identifier: 'mssql.backup.checksum', support: 'Supported' },
      { identifier: 'mssql.backup.differential', support: 'Unsupported' },
      { identifier: 'vendor.custom-feature', support: 'Unknown' },
    ]
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities, capabilitiesRevision: 'c1-abc', capabilitiesReportedAt: '2026-10-06T12:00:00Z' })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    expect(screen.queryByRole('heading', { name: 'Bildirilen yetenekler' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const dialog = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    const section = dialog.getByRole('heading', { name: 'Bildirilen yetenekler' }).parentElement!
    expect(within(section).getAllByText('Destekleniyor')).toHaveLength(2)
    expect(within(section).getByText('Desteklenmiyor')).toBeInTheDocument()
    expect(within(section).getByText('Bilinmiyor')).toBeInTheDocument()
    expect(within(section).getByText('vendor.custom-feature')).toBeInTheDocument()
    expect(within(section).getByText('MSSQL Tam Yedekleme')).toBeInTheDocument()
    expect(dialog.getByText('c1-abc')).toBeInTheDocument()
  })

  it('says capabilities were not reported yet instead of inventing support', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: [] })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(within(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).getByText('Yetenekler henüz bildirilmedi.')).toBeVisible()
  })

  it('shows only this computer\'s backup jobs', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([
      { id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null, nextOccurrenceAt: null },
      { id: 'job-2', name: 'Başka bilgisayarın işi', agentId: 'agent-z', enabled: true, lastRun: null, nextOccurrenceAt: null },
    ] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    expect(await screen.findByText('Muhasebe')).toBeInTheDocument()
    expect(screen.queryByText('Başka bilgisayarın işi')).not.toBeInTheDocument()
  })

  it('keeps job links available when status data fails', async () => {
    jobStatusState.error = new Error('status unavailable')
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null }] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarın yedekleme işleri' }))
    expect(await section.findByRole('link', { name: 'Muhasebe' })).toBeVisible()
    expect(section.getByText('Sağlık bilgisi alınamadı.')).toBeVisible()
    expect(section.getByRole('combobox', { name: 'Durum' })).toBeDisabled()
  })

  it('filters this computer’s jobs by backup status', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null }] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarın yedekleme işleri' }))
    await section.findByRole('link', { name: 'Muhasebe' })
    fireEvent.change(section.getByRole('combobox', { name: 'Durum' }), { target: { value: 'attention' } })
    expect(section.queryByRole('link', { name: 'Muhasebe' })).not.toBeInTheDocument()
    expect(section.getByText('Aramanızla eşleşen iş yok.')).toBeVisible()
  })

  it('uses the jobs list empty state when this computer has no jobs', async () => {
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarın yedekleme işleri' }))
    expect(await section.findByText('Bu bilgisayar için tanımlı yedekleme işi yok.')).toBeVisible()
    expect(section.queryByRole('table')).not.toBeInTheDocument()
  })

  it('keeps the job details and link available in narrow cards', async () => {
    setViewport(false)
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null, nextOccurrenceAt: null, createdAt: '2026-01-01T00:00:00Z' }] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarın yedekleme işleri' }))
    expect(await section.findByRole('link', { name: 'Muhasebe' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-1')
    expect(section.getByText('İlk yedek bekleniyor', { selector: 'span' })).toBeVisible()
    expect(section.getByText('Etkin')).toBeVisible()
    expect(section.getByText('Zamanlanmadı')).toBeVisible()
    expect(section.getByRole('list', { name: 'Bu bilgisayarın yedekleme işleri' })).toBeVisible()
  })

  it('sorts this computer’s jobs by newest creation and lets the reader sort by name', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([
      { id: 'a', name: 'Alfa', agentId: 'agent-a', enabled: true, createdAt: '2026-01-01T00:00:00Z' },
      { id: 'b', name: 'Zeta', agentId: 'agent-a', enabled: true, createdAt: '2026-02-01T00:00:00Z' },
    ] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarın yedekleme işleri' }))
    await section.findByRole('link', { name: 'Zeta' })
    const names = () => section.getAllByRole('row').slice(1).map(row => within(row).getAllByRole('cell')[0].textContent)
    expect(names()).toEqual(['Zeta', 'Alfa'])
    fireEvent.click(within(section.getByRole('columnheader', { name: 'Yedekleme işi' })).getByRole('button'))
    expect(names()).toEqual(['Alfa', 'Zeta'])
    expect(section.getByRole('searchbox')).toBeInTheDocument()
  })

  it('links each job to its details and lists the discovered databases only for a computer that can scan', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null, nextOccurrenceAt: null }] as never)
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: [{ identifier: 'discovery.database-inventory', support: 'Supported' }] })
    const view = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    expect(await screen.findByRole('link', { name: 'Muhasebe' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-1')
    expect(screen.queryByRole('link', { name: 'Bulunan veritabanı sunucuları' })).not.toBeInTheDocument()
    view.unmount()
    vi.mocked(api.getAgent).mockResolvedValue(agent)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    expect(screen.queryByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' })).not.toBeInTheDocument()
  })

  it('tells the reader what to check when an active computer is offline, and says Bilinmiyor when the connection is unknown', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, connectivity: 'offline' })
    const view = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    expect(await screen.findByText(/yedekleme programının çalıştığını kontrol edin/)).toBeInTheDocument()
    view.unmount()
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, connectivity: 'unknown' })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    expect(await screen.findByText('Bilinmiyor')).toBeInTheDocument()
    expect(screen.queryByText(/yedekleme programının çalıştığını kontrol edin/)).not.toBeInTheDocument()
  })

  it('requires focused confirmation before an administrator removes a computer and invalidates only related scopes', async () => {
    const { client } = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const invalidate = vi.spyOn(client, 'invalidateQueries')
    fireEvent.click(await screen.findByRole('button', { name: 'Bilgisayar kaydını iptal et' }))
    const dialog = await screen.findByRole('dialog')
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Vazgeç' })).toHaveFocus())
    expect(api.revokeAgent).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'İptali onayla' }))
    await waitFor(() => expect(api.revokeAgent).toHaveBeenCalledWith('tenant-a', 'agent-a'))
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'agents'] }))
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'dashboard'] })
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'backup-jobs'] })
  })

  it('colours the confirm button red like the button that opened the dialog', async () => {
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const trigger = await screen.findByRole('button', { name: 'Bilgisayar kaydını iptal et' })
    fireEvent.click(trigger)
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('button', { name: 'İptali onayla' }).className).toBe(trigger.className)
  })

  it('for a revoked computer shows the exact last seen time and no list of databases to back up', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, status: 'Revoked', operationalStatus: 'Revoked', capabilities: supportedAgent.capabilities as AgentDetail['capabilities'], lastSeenAt: new Date(Date.now() - 5000).toISOString() })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const header = (await screen.findByRole('heading', { level: 1, name: 'SQL-01' })).closest('header')!
    expect(within(header).queryByText(/şimdi/)).not.toBeInTheDocument()
    expect(within(header).getByText(/Son görülme: .*\d{4}/)).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' })).not.toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Bulunan veritabanı sunucuları' })).not.toBeInTheDocument()
    expect(discoveryApi.getDiscoveryInstances).not.toHaveBeenCalled()
  })

  it('updates the page at once after the revoke: one status, and its jobs inactive', async () => {
    let revoked = false
    vi.mocked(api.getAgent).mockImplementation(async () => revoked ? { ...agent, status: 'Revoked', operationalStatus: 'Revoked' } : agent)
    vi.mocked(api.revokeAgent).mockImplementation(async () => { revoked = true })
    vi.mocked(jobsApi.getBackupJobs).mockImplementation(async () => [{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, agentRevoked: revoked, lastRun: null, nextOccurrenceAt: '2026-11-20T02:00:00Z' }] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const jobRow = (await screen.findByRole('link', { name: 'Muhasebe' })).closest('tr')!
    expect(within(jobRow).getByText('Etkin')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Bilgisayar kaydını iptal et' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'İptali onayla' }))
    const header = (await screen.findByRole('heading', { level: 1, name: 'SQL-01' })).closest('header')!
    await waitFor(() => expect(within(header).getByText('İptal edildi')).toBeInTheDocument())
    expect(within(header).queryByText('Çevrimiçi')).not.toBeInTheDocument()
    await waitFor(() => expect(within(jobRow).getByText('Devre dışı')).toBeInTheDocument())
    expect(within(jobRow).getByText('Zamanlanmadı')).toBeInTheDocument()
  })
})
describe('Adding a computer from the new-computer page', () => {
  it('shows policy off and disables token creation, while admin may enable enrollment', async () => {
    vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: false })
    mount(<AgentRegisterPage />)
    const toggle = await screen.findByRole('switch', { name: "Yeni bilgisayar kayıtlarına izin ver" })
    expect(toggle).toHaveAttribute('aria-checked', 'false')
    expect(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).toBeDisabled()
    fireEvent.click(toggle)
    await waitFor(() => expect(api.setEnrollmentPolicy).toHaveBeenCalledWith('tenant-a', true))
  })

  it('shows plaintext once without query or mutation cache persistence, and clears it on close', async () => {
    const { client } = mount(<AgentRegisterPage />)
    await screen.findByRole('switch')
    fireEvent.click(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Bilgisayarın adı' }), { target: { value: 'Office' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'İleri' }))
    fireEvent.click(within(dialog).getByRole('button', { name: "Kayıt anahtarı oluştur" }))
    expect(await screen.findByDisplayValue('secret-once-only')).toBeInTheDocument()
    expect(api.createEnrollmentToken).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal))
    expect(within(dialog).getByText(/Anahtarı paylaşmayın/)).toBeInTheDocument()
    expect(JSON.stringify(client.getQueryCache().getAll().map((query) => query.state.data))).not.toContain('secret-once-only')
    expect(client.getMutationCache().getAll()).toHaveLength(0)
    expect(screen.queryByText('internal-user-id')).not.toBeInTheDocument()
    expect(screen.queryByText('token-a')).not.toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Kapat' }))
    await waitFor(() => expect(screen.queryByDisplayValue('secret-once-only')).not.toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' }))
    expect(await screen.findByRole('dialog')).toBeInTheDocument()
    expect(screen.queryByDisplayValue('secret-once-only')).not.toBeInTheDocument()
  })

  it('revokes an active token only after confirmation', async () => {
    const { client } = mount(<AgentRegisterPage />)
    const invalidate = vi.spyOn(client, 'invalidateQueries')
    const revoke = await screen.findByRole('button', { name: /^İptal et — .* tarihinde oluşturulan kayıt anahtarı$/ })
    expect(revoke.getAttribute('aria-label')!.startsWith(revoke.textContent!)).toBe(true) // WCAG 2.5.3: the visible label opens the name
    fireEvent.click(revoke)
    const dialog = await screen.findByRole('dialog')
    expect(api.revokeEnrollmentToken).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'İptali onayla' }))
    await waitFor(() => expect(api.revokeEnrollmentToken).toHaveBeenCalledWith('tenant-a', 'token-a'))
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'agent-enrollment-tokens'] }))
  })

  it('aborts token issuance on unmount and ignores late plaintext responses', async () => {
    const { promise, resolve } = Promise.withResolvers<CreatedEnrollmentToken>()
    vi.mocked(api.createEnrollmentToken).mockReturnValue(promise)
    const onCreated = vi.fn()
    const view = mount(<AddAgentDialog tenantId="tenant-a" onClose={vi.fn()} onCreated={onCreated} />)
    fireEvent.change(await screen.findByRole('textbox', { name: 'Bilgisayarın adı' }), { target: { value: 'Office' } })
    fireEvent.click(await screen.findByRole('button', { name: 'İleri' }))
    fireEvent.click(await screen.findByRole('button', { name: "Kayıt anahtarı oluştur" }))
    const signal = vi.mocked(api.createEnrollmentToken).mock.calls[0]![1]
    view.unmount()
    expect(signal.aborted).toBe(true)
    await act(async () => { resolve({ tokenId: 'token-b', token: 'late-secret', expiresAt: '2026-10-07T10:00:00Z' }) })
    expect(onCreated).not.toHaveBeenCalled()
  })

  it('clears plaintext when the tenant changes without a route unmount', async () => {
    const { client, rerender } = mount(<AgentRegisterPage />)
    await screen.findByRole('switch')
    fireEvent.click(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Bilgisayarın adı' }), { target: { value: 'Office' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'İleri' }))
    fireEvent.click(within(dialog).getByRole('button', { name: "Kayıt anahtarı oluştur" }))
    await screen.findByDisplayValue('secret-once-only')
    tenancy.tenantId = 'tenant-b'
    rerender(<QueryClientProvider client={client}><MemoryRouter initialEntries={['/tenants/tenant-a/agents']}><Routes><Route path="/tenants/:tenantId/agents/:id" element={<AgentRegisterPage />} /><Route path="*" element={<AgentRegisterPage />} /></Routes></MemoryRouter></QueryClientProvider>)
    await waitFor(() => expect(screen.queryByDisplayValue('secret-once-only')).not.toBeInTheDocument())
    expect(api.getEnrollmentPolicy).toHaveBeenCalledWith('tenant-b', expect.any(AbortSignal))
  })
})
