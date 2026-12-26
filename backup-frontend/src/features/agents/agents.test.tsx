/// <reference lib="es2024.promise" />
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { render } from '@/test/render'
import { searchFor } from '@/test/search'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import type { ReactNode } from 'react'
import { ClientsPage } from '@/pages/clients/clients-page'
import { ClientDetailPage } from '@/pages/clients/client-detail-page'
import { AgentRegisterPage } from '@/pages/clients/agent-register-page'
import { DiscoveryPage } from '@/pages/discovery/discovery-page'
import { AddAgentDialog } from './add-agent-dialog'
import type { AgentDetail, CreatedEnrollmentToken } from './types'
import * as api from './api'
import { ApiError } from '@/lib/api/client'
import * as jobsApi from '@/features/backup-jobs/api'
import * as discoveryApi from '@/features/discovery/api'
import { makeDatabase, makeDetail, makeInstance, supportedAgent } from '@/features/discovery/test-fixtures'
import { setViewport } from '@/test/viewport'
import * as uploadApi from '@/features/upload-bandwidth/api'
import * as dashboardApi from '@/features/dashboard/api'
import * as backupsApi from '@/features/backups/api'
import * as localDisksApi from '@/features/local-disks/api'
import * as fileBrowseApi from '@/features/file-browsing/api'

const tenancy = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Test' } }))
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJobs: vi.fn(), getHealthTimeline: vi.fn() }))
vi.mock('@/features/discovery/api', () => ({ getDiscoveryAgents: vi.fn(), getDiscoveryInstances: vi.fn(), getDiscoveryInstance: vi.fn() }))
vi.mock('@/features/upload-bandwidth/api', () => ({ getUploadBandwidth: vi.fn(), setUploadBandwidth: vi.fn() }))
vi.mock('@/features/dashboard/api', () => ({ getHealthSummary: vi.fn() }))
vi.mock('@/features/backups/api', () => ({ getBackups: vi.fn(), getBackup: vi.fn() }))
vi.mock('@/features/local-disks/api', () => ({ getLocalDisks: vi.fn(), createLocalDisk: vi.fn(), deleteLocalDisk: vi.fn() }))
vi.mock('@/features/file-browsing/api', () => ({ createFileBrowse: vi.fn(), getFileBrowse: vi.fn() }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => tenancy }))
vi.mock('./api', () => ({ getAgentDistribution: vi.fn(), getAgents: vi.fn(), getAgent: vi.fn(), revokeAgent: vi.fn(), getEnrollmentPolicy: vi.fn(), setEnrollmentPolicy: vi.fn(), getEnrollmentTokens: vi.fn(), getEnrollmentTokenStatus: vi.fn(), createEnrollmentToken: vi.fn(), revokeEnrollmentToken: vi.fn() }))

const agent: AgentDetail = {
  agentId: 'agent-a', hostName: 'SQL-01', platform: 'Windows', status: 'Active',
  connectivity: 'online', operationalStatus: 'Online', agentVersion: '1.2.0', protocolVersion: '1.0',
  lastSeenAt: '2026-10-06T12:00:00Z', lastHeartbeatAt: null, lastConnectedAt: null,
  capabilityRevision: '2', capabilities: [{ identifier: 'backup.mssql', support: 'Supported', version: '1.0', metadata: null }],
  runtimeVersion: '.NET 10', osDescription: 'Windows Server', enrolledAt: '2026-10-01T10:00:00Z',
  capabilitiesRevision: null, capabilitiesReportedAt: null,
}

function mount(content: ReactNode, path = '/tenants/tenant-a/agents') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><Routes><Route path="/tenants/:tenantId/agents/:id" element={content} /><Route path="*" element={content} /></Routes></MemoryRouter></QueryClientProvider>)
  return { client, ...view }
}

async function openRevoke() {
  await userEvent.click(await screen.findByRole('button', { name: 'Diğer' }))
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Bilgisayar kaydını iptal et…' }))
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getAgentDistribution).mockResolvedValue({ serverUrl: 'https://backend.example:7443', packages: { 'win-x64': true, 'linux-x64': true, 'win-x64-setup': true } })
  Object.assign(tenancy, { tenantId: 'tenant-a' })
  vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([])
  vi.mocked(jobsApi.getHealthTimeline).mockResolvedValue({ jobs: [] } as never)
  vi.mocked(uploadApi.getUploadBandwidth).mockResolvedValue({ minimumBytesPerSecond: 1000, maximumBytesPerSecond: 1_000_000_000, tenant: { bytesPerSecond: null, profileId: null }, agents: [], jobs: [] })
  vi.mocked(dashboardApi.getHealthSummary).mockResolvedValue({ jobs: [] } as never)
  vi.mocked(backupsApi.getBackups).mockResolvedValue({ totalCount: 0, items: [] } as never)
  vi.mocked(backupsApi.getBackup).mockResolvedValue(undefined as never)
  vi.mocked(discoveryApi.getDiscoveryAgents).mockResolvedValue({ items: [] })
  vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [] })
  vi.mocked(api.getAgents).mockResolvedValue([agent])
  vi.mocked(api.getAgent).mockResolvedValue(agent)
  vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: true, changedAt: null })
  vi.mocked(api.getEnrollmentTokens).mockResolvedValue([{ tokenId: 'token-a', createdAt: '2026-10-06T10:00:00Z', expiresAt: '2026-10-07T10:00:00Z', createdBy: 'internal-user-id' }])
  const expiresAt = new Date(Date.now() + 60 * 60_000).toISOString()
  vi.mocked(api.createEnrollmentToken).mockResolvedValue({ tokenId: 'token-b', token: 'secret-once-only', expiresAt })
  vi.mocked(api.getEnrollmentTokenStatus).mockResolvedValue({ tokenId: 'token-b', expiresAt, state: 'Active', agentId: null })
  vi.mocked(api.revokeAgent).mockResolvedValue(undefined)
  vi.mocked(api.revokeEnrollmentToken).mockResolvedValue(undefined)
  vi.mocked(api.setEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: false, changed: true })
})

describe('Backup computers list', () => {
  it('leads with name, online state, platform, version and last seen, and keeps id and capabilities out of the list', async () => {
    const threeHoursAgo = new Date(Date.now() - 3 * 3_600_000).toISOString()
    vi.mocked(api.getAgents).mockResolvedValue([{ ...agent, lastSeenAt: threeHoursAgo }])
    mount(<ClientsPage />)
    expect(screen.getByRole('heading', { level: 1, name: 'Bilgisayarlar' })).toBeInTheDocument()
    const link = await screen.findByRole('link', { name: 'SQL-01' })
    expect(link).toHaveAttribute('href', '/tenants/tenant-a/agents/agent-a')
    const row = link.closest('tr')!
    expect(within(row).getByText('Çevrimiçi')).toBeInTheDocument()
    expect(within(row).getByText('3 saat önce')).toHaveAttribute('title', expect.stringContaining('2026'))
    expect(within(row).queryByText('Windows')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sütunlar' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Platform' }))
    for (const shown of ['Windows', '1.2.0']) expect(within(row).getByText(shown)).toBeInTheDocument()
    for (const hidden of ['agent-a', /yetenek/]) expect(within(row).queryByText(hidden)).not.toBeInTheDocument()
    expect(api.getAgents).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal), false)
  })

  it('hides revoked computers by default and asks the API for them only when the toggle is on', async () => {
    vi.mocked(api.getAgents).mockImplementation(async (_tenant, _signal, includeRevoked) => includeRevoked
      ? [agent, { ...agent, agentId: 'agent-r', hostName: 'Revoked host', status: 'Revoked', operationalStatus: 'Revoked' }]
      : [agent])
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'SQL-01' })
    expect(screen.queryByRole('link', { name: 'Revoked host' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /İptal edilenler/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Göster' }))
    expect(await screen.findByRole('link', { name: 'Revoked host' })).toBeInTheDocument()
    expect(api.getAgents).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal), true)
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
    expect(within(card).getByText('Windows')).toBeInTheDocument()
  })

  it('does not offer enrollment on a phone', async () => {
    setViewport(false)
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'SQL-01' })
    expect(screen.queryByRole('link', { name: 'Yeni bilgisayar kaydı' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).not.toBeInTheDocument()
  })

  it('filters by name and connection state', async () => {
    vi.mocked(api.getAgents).mockResolvedValue([agent, { ...agent, agentId: 'agent-b', hostName: 'Depo-PC', connectivity: 'offline' }])
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'Depo-PC' })
    searchFor(screen.getByRole('searchbox', { name: 'Bilgisayar ara' }), 'sql')
    expect(screen.queryByRole('link', { name: 'Depo-PC' })).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'SQL-01' })).toBeInTheDocument()
    searchFor(screen.getByRole('searchbox', { name: 'Bilgisayar ara' }), '')
    await userEvent.click(screen.getAllByRole('button', { name: /^Durum/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: /Çevrimdışı/ }))
    expect(screen.queryByRole('link', { name: 'SQL-01' })).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Depo-PC' })).toBeInTheDocument()
  })

  it('with no computers offers one primary action', async () => {
    vi.mocked(api.getAgents).mockResolvedValue([])
    mount(<ClientsPage />)
    await screen.findByText(/Henüz yedekleme bilgisayarı eklenmedi/)
    expect(screen.getAllByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).toHaveLength(1)
  })
  it('keeps the same header on every computers tab', async () => {
    vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: true, changedAt: null })
    vi.mocked(api.getEnrollmentTokens).mockResolvedValue([])
    vi.mocked(discoveryApi.getDiscoveryAgents).mockResolvedValue({ items: [] })
    vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [] })
    for (const page of [<ClientsPage key="clients" />, <DiscoveryPage key="discovery" />, <AgentRegisterPage key="enrollment" />]) {
      const view = mount(page, '/tenants/tenant-a/agents')
      expect(await screen.findByRole('heading', { level: 1, name: 'Bilgisayarlar' })).toBeInTheDocument()
      expect(screen.getByText('Veritabanı yedeklerini alan bilgisayarlar ve açık olup olmadıkları.')).toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).toBeInTheDocument()
      view.unmount()
    }
  })

  it('pages through computers and sorts them by name', async () => {
    vi.mocked(api.getAgents).mockResolvedValue(Array.from({ length: 26 }, (_, index) => ({
      ...agent, agentId: `agent-${index}`, hostName: `Computer ${String(index + 1).padStart(2, '0')}`,
    })))
    mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'Computer 01' })
    expect(screen.queryByRole('link', { name: 'Computer 26' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(screen.getByRole('link', { name: 'Computer 26' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Bilgisayar/ }))
    expect(screen.getByRole('link', { name: 'Computer 01' })).toBeInTheDocument()
  })

  it('shows the job count and protection summary per computer', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, agentRevoked: false, schedule: { enabled: true }, lastRun: null, createdAt: '2026-10-01T00:00:00Z', nextOccurrenceAt: null, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 } }] as never)
    vi.mocked(backupsApi.getBackups).mockResolvedValue({ items: [{ id: 'run-1', completedAt: '2026-10-05T00:00:00Z' }], totalCount: 1, page: 1, pageSize: 1 } as never)
    mount(<ClientsPage />)
    const row = (await screen.findByRole('link', { name: 'SQL-01' })).closest('tr')!
    expect(within(row).getByText('Korunuyor')).toBeInTheDocument()
  })

  it('has no detectable accessibility violations on the computers list', async () => {
    const { container } = mount(<ClientsPage />)
    await screen.findByRole('link', { name: 'SQL-01' })
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })
    expect(result.violations).toEqual([])
  })
})

it('opens a section from the URL and loads only the active tab', async () => {
  vi.mocked(localDisksApi.getLocalDisks).mockResolvedValue([])
  mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a?tab=disks')
  expect(await screen.findByRole('region', { name: 'Yerel diskler' })).toBeVisible()
  expect(discoveryApi.getDiscoveryInstances).not.toHaveBeenCalled()
  expect(jobsApi.getBackupJobs).not.toHaveBeenCalled()
  expect(backupsApi.getBackups).not.toHaveBeenCalled()
})

describe('Backup computer page', () => {
  const openTab = async (name: string) => userEvent.click(await screen.findByRole('tab', { name }))

  it('shows and edits the computer upload limit', async () => {
    vi.mocked(uploadApi.getUploadBandwidth).mockResolvedValue({ minimumBytesPerSecond: 100000, maximumBytesPerSecond: 1_250_000_000, tenant: { bytesPerSecond: null, profileId: null }, agents: [{ agentId: 'agent-a', bytesPerSecond: 500_000_000, profileId: null }], jobs: [] })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    expect(await screen.findByText(/Mbit\/sn/)).toBeVisible()
    await userEvent.click(screen.getByRole('button', { name: 'Düzenle: Yükleme hızı sınırı' }))
    expect(await screen.findByRole('dialog')).toHaveAccessibleName(/SQL-01/)
  })

  it('has no detectable accessibility violations on the computer tabs', async () => {
    vi.mocked(fileBrowseApi.createFileBrowse).mockResolvedValue({ status: 'completed', entries: [] } as never)
    for (const tab of ['Veritabanları', 'Yedekleme işleri', 'Kaynaklar', 'Diskler']) {
      const { container, unmount } = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
      await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
      await openTab(tab)
      const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })
      expect(result.violations).toEqual([])
      unmount()
    }
  })
  it('has no detectable accessibility violations on the computer page', async () => {
    const { container } = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })
    expect(result.violations).toEqual([])
  })

  it('shows the databases found on this computer, with whether each can be backed up', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: supportedAgent.capabilities as AgentDetail['capabilities'] })
    vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [makeInstance(), makeInstance({ id: 'inst-2', displayName: 'Kilitli sunucu', access: 'CredentialsRequired' })] })
    vi.mocked(discoveryApi.getDiscoveryInstance).mockResolvedValue(makeDetail({ databases: [makeDatabase({ name: 'ERP' }), makeDatabase({ name: 'master', isSystem: true, fullBackup: 'Unsupported' })] }))
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Veritabanları')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' }))
    expect(await section.findByText('ERP')).toBeVisible()
    expect(section.getByText('master')).toBeVisible()
    expect(section.getAllByText('SQL Server (default)').length).toBeGreaterThan(0)
    expect(section.getByText('Kilitli sunucu')).toBeVisible()
    expect(section.getByText('Liste alınamadı')).toBeVisible()
    expect(discoveryApi.getDiscoveryInstances).toHaveBeenCalledWith('tenant-a', { agentId: 'agent-a' }, expect.any(AbortSignal))
    expect(discoveryApi.getDiscoveryInstance).not.toHaveBeenCalledWith('tenant-a', 'inst-2', expect.anything())
  })

  it('shows the databases of a server whose login fails as a muted last known list without availability pills', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: supportedAgent.capabilities as AgentDetail['capabilities'] })
    vi.mocked(discoveryApi.getDiscoveryInstances).mockResolvedValue({ items: [makeInstance({ access: 'Error', accessReasonCode: 'server_tls_unavailable' })] })
    vi.mocked(discoveryApi.getDiscoveryInstance).mockResolvedValue(makeDetail({ access: 'Error', accessReasonCode: 'server_tls_unavailable', databases: [makeDatabase({ name: 'ERP' })] }))
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Veritabanları')
    const section = within(await screen.findByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' }))
    expect(await section.findByText('ERP')).toBeVisible()
    expect(section.getAllByText('Son bilinen liste').length).toBeGreaterThan(0)
    expect(section.getByText('Liste güncel değil. Son güncelleme: 2 Eki 2026 08:00')).toBeVisible()
    expect(section.queryByText('Yedeklenemez')).not.toBeInTheDocument()
    expect(section.queryByText('Yedeklenebilir')).not.toBeInTheDocument()
  })

  it('keeps platform, versions, identifiers and lifecycle in collapsed, copyable technical details', async () => {
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    for (const value of ['agent-a', '.NET 10']) expect(screen.queryByText(value)).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const dialog = within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
    for (const value of ['agent-a', 'Windows Server', '1.2.0', '.NET 10']) expect(dialog.getByText(value)).toBeVisible()
    expect(dialog.getByRole('button', { name: 'Kopyala' })).toBeInTheDocument()
  })

  it('lists reported capabilities under technical details with separate supported, unsupported and unknown states', async () => {
    const capabilities = [
      { identifier: 'mssql.backup.full', support: 'Supported', version: null, metadata: { scope: 'agent' } },
      { identifier: 'mssql.backup.checksum', support: 'Supported', version: null, metadata: null },
      { identifier: 'mssql.backup.differential', support: 'Unsupported', version: null, metadata: null },
      { identifier: 'vendor.custom-feature', support: 'Unknown', version: null, metadata: null },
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
    expect(within(section).getByText('MSSQL tam yedek')).toBeInTheDocument()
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
      { id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null, nextOccurrenceAt: null, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 } },
      { id: 'job-2', name: 'Başka bilgisayarın işi', agentId: 'agent-z', enabled: true, lastRun: null, nextOccurrenceAt: null, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 } },
    ] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Yedekleme işleri')
    expect(await screen.findByText('Muhasebe')).toBeInTheDocument()
    expect(screen.queryByText('Başka bilgisayarın işi')).not.toBeInTheDocument()
  })

  it('sorts this computer’s jobs by newest creation and lets the reader sort by name', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([
      { id: 'a', name: 'Alfa', agentId: 'agent-a', enabled: true, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 }, createdAt: '2026-01-01T00:00:00Z' },
      { id: 'b', name: 'Zeta', agentId: 'agent-a', enabled: true, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 }, createdAt: '2026-02-01T00:00:00Z' },
    ] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Yedekleme işleri')
    const table = await screen.findByRole('table', { name: 'Bu bilgisayarın yedekleme işleri' })
    const section = within(table)
    await section.findByRole('link', { name: 'Zeta' })
    const names = () => section.getAllByRole('row').slice(1).map(row => within(row).getAllByRole('cell')[0]!.textContent)
    expect(names()).toEqual(['Zeta', 'Alfa'])
    fireEvent.click(within(section.getByRole('columnheader', { name: 'Ad' })).getByRole('button'))
    expect(names()).toEqual(['Alfa', 'Zeta'])
    expect(screen.getByRole('searchbox')).toBeInTheDocument()
  })

  it('links each job to its details and lists the discovered databases only for a computer that can scan', async () => {
    vi.mocked(jobsApi.getBackupJobs).mockResolvedValue([{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, lastRun: null, nextOccurrenceAt: null, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 } }] as never)
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, capabilities: [{ identifier: 'discovery.database-inventory', support: 'Supported', version: null, metadata: null }] })
    const view = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Yedekleme işleri')
    expect(await screen.findByRole('link', { name: 'Muhasebe' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-1')
    view.unmount()
    vi.mocked(api.getAgent).mockResolvedValue(agent)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    await openTab('Veritabanları')
    expect(screen.getByText('Bu bilgisayar veritabanı keşfini desteklemiyor.')).toBeInTheDocument()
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

  it('shows the upload limit as a row of the computer information card', async () => {
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const card = await screen.findByRole('region', { name: 'Bilgisayar bilgileri' })
    expect(within(card).getByText('Yükleme hızı sınırı')).toBeInTheDocument()
    expect(await within(card).findByRole('button', { name: 'Düzenle: Yükleme hızı sınırı' })).toBeInTheDocument()
    expect(within(card).getByRole('button', { name: 'Profil ata' })).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Bilgisayar kaydı' })).not.toBeInTheDocument()
  })

  it('shows a rounded limit without a profile, one technical details block and no repeated last seen', async () => {
    vi.mocked(uploadApi.getUploadBandwidth).mockResolvedValue({ minimumBytesPerSecond: 1000, maximumBytesPerSecond: 1_000_000_000, tenant: { bytesPerSecond: null, profileId: null }, agents: [{ agentId: 'agent-a', bytesPerSecond: 10_485_760, profileId: null }], jobs: [] })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const card = await screen.findByRole('region', { name: 'Bilgisayar bilgileri' })
    expect(await within(card).findByText('83,9 Mbit/sn')).toBeInTheDocument()
    expect(within(card).queryByText(/Atanan profil/)).not.toBeInTheDocument()
    expect(within(card).queryByText('Son görülme')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(screen.getByRole('region', { name: 'Teknik ayrıntılar' })).toHaveTextContent('10.485.760 B/sn')
  })

  it('offers no revoke for a computer that is already revoked', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, status: 'Revoked', operationalStatus: 'Revoked' })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1, name: 'SQL-01' })
    expect(screen.queryByRole('button', { name: 'Diğer' })).not.toBeInTheDocument()
  })

  it('hides revoking a computer on a phone', async () => {
    setViewport(false)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await screen.findByRole('heading', { level: 1 })
    expect(screen.queryByRole('button', { name: 'Diğer' })).not.toBeInTheDocument()
  })

  it('requires focused confirmation before an administrator removes a computer and invalidates only related scopes', async () => {
    const { client } = mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const invalidate = vi.spyOn(client, 'invalidateQueries')
    await openRevoke()
    const dialog = await screen.findByRole('alertdialog')
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Vazgeç' })).toHaveFocus())
    expect(api.revokeAgent).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'İptali onayla' }))
    await waitFor(() => expect(api.revokeAgent).toHaveBeenCalledWith('tenant-a', 'agent-a'))
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'agents'] }))
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'dashboard'] })
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['tenant', 'tenant-a', 'backup-jobs'] })
  })

  it('confirms revoking with a destructive button and keeps a refusal in the dialog', async () => {
    vi.mocked(api.revokeAgent).mockRejectedValue(new ApiError(403, { error: 'forbidden' }))
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openRevoke()
    const dialog = await screen.findByRole('alertdialog')
    const confirm = within(dialog).getByRole('button', { name: 'İptali onayla' })
    expect(confirm.className).toContain('destructive')
    fireEvent.click(confirm)
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument()
  })

  it('for a revoked computer shows the exact last seen time and no list of databases to back up', async () => {
    vi.mocked(api.getAgent).mockResolvedValue({ ...agent, status: 'Revoked', operationalStatus: 'Revoked', capabilities: supportedAgent.capabilities as AgentDetail['capabilities'], lastSeenAt: new Date(Date.now() - 5000).toISOString() })
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    const header = (await screen.findByRole('heading', { level: 1, name: 'SQL-01' })).closest('header')!
    expect(within(header).queryByText(/şimdi/)).not.toBeInTheDocument()
    expect(within(header).getByText(/Son görülme: .*\d{4}/)).toBeInTheDocument()
    await openTab('Veritabanları')
    expect(screen.getByText('Bilgisayar iptal edildiği için veritabanı listesi gösterilmiyor.')).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Bu bilgisayarda bulunan veritabanları' })).not.toBeInTheDocument()
    expect(discoveryApi.getDiscoveryInstances).not.toHaveBeenCalled()
  })

  it('updates the page at once after the revoke: one status, and its jobs inactive', async () => {
    let revoked = false
    vi.mocked(api.getAgent).mockImplementation(async () => revoked ? { ...agent, status: 'Revoked', operationalStatus: 'Revoked' } : agent)
    vi.mocked(api.revokeAgent).mockImplementation(async () => { revoked = true })
    vi.mocked(jobsApi.getBackupJobs).mockImplementation(async () => [{ id: 'job-1', name: 'Muhasebe', agentId: 'agent-a', enabled: true, configuration: { engine: 'mssql', database: 'ERP', host: 'db', port: 1433 }, agentRevoked: revoked, lastRun: null, nextOccurrenceAt: '2026-11-20T02:00:00Z' }] as never)
    mount(<ClientDetailPage />, '/tenants/tenant-a/agents/agent-a')
    await openTab('Yedekleme işleri')
    expect(within((await screen.findByRole('link', { name: 'Muhasebe' })).closest('tr')!).getByText('İlk yedek bekleniyor')).toBeInTheDocument()
    await openTab('Özet')
    await openRevoke()
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'İptali onayla' }))
    const header = (await screen.findByRole('heading', { level: 1, name: 'SQL-01' })).closest('header')!
    await waitFor(() => expect(within(header).getByText('İptal edildi')).toBeInTheDocument())
    expect(within(header).queryByText('Çevrimiçi')).not.toBeInTheDocument()
    await openTab('Yedekleme işleri')
    const jobRow = (await screen.findByRole('link', { name: 'Muhasebe' })).closest('tr')!
    await waitFor(() => expect(within(jobRow).getByText('Bilgisayar iptal edildi')).toBeInTheDocument())
    expect(within(jobRow).getAllByText('-').length).toBeGreaterThan(0)
  })
})
describe('Adding a computer from the new-computer page', () => {
  it('shows policy off and disables token creation, while admin may enable enrollment', async () => {
    vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: false, changedAt: null })
    mount(<AgentRegisterPage />)
    const toggle = await screen.findByRole('switch', { name: "Yeni bilgisayar kayıtlarına izin ver" })
    expect(toggle).toHaveAttribute('aria-checked', 'false')
    expect(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' })).toBeDisabled()
    fireEvent.click(toggle)
    await waitFor(() => expect(api.setEnrollmentPolicy).toHaveBeenCalledWith('tenant-a', true))
  })
  it('closes the add dialog when enrollment is switched off', async () => {
    vi.mocked(api.setEnrollmentPolicy).mockImplementation(async () => {
      vi.mocked(api.getEnrollmentPolicy).mockResolvedValue({ tenantId: 'tenant-a', enabled: false, changedAt: null })
      return { tenantId: 'tenant-a', enabled: false, changed: true }
    })
    mount(<AgentRegisterPage />)
    const toggle = await screen.findByRole('switch', { name: "Yeni bilgisayar kayıtlarına izin ver" })
    fireEvent.click(screen.getByRole('button', { name: 'Yedekleme bilgisayarı ekle' }))
    await screen.findByRole('dialog')
    fireEvent.click(toggle)
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    await waitFor(() => expect(api.setEnrollmentPolicy).toHaveBeenCalledWith('tenant-a', false))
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
    const revoke = await screen.findByRole('button', { name: /^İptal et - .* tarihinde oluşturulan kayıt anahtarı$/ })
    expect(revoke.getAttribute('aria-label')!.startsWith(revoke.textContent!)).toBe(true)
    fireEvent.click(revoke)
    const dialog = await screen.findByRole('alertdialog')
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
    const signal = await waitFor(() => { const call = vi.mocked(api.createEnrollmentToken).mock.calls[0]; expect(call).toBeDefined(); return call![1] })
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
