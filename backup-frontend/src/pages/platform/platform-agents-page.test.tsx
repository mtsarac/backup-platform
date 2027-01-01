import { beforeEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as api from '@/features/platform/api'
import { makePlatformAgent, paged, renderPlatform } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { setViewport } from '@/test/viewport'
import { PlatformAgentsPage } from './platform-agents-page'
import { axeViolations } from '@/test/axe'

vi.mock('@/features/platform/api')

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getTenants).mockResolvedValue(paged([{ tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 1, agentCount: 1, enrollmentEnabled: true, planId: null, planName: null }]))
  vi.mocked(api.getTenant).mockResolvedValue({ tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 1, enabledBackupJobs: 1, agents: { total: 1, online: 1, offline: 0, unknown: 0, disabled: 0, revoked: 0 }, enrollment: { enabled: true, changedAt: null } })
  vi.mocked(api.getPlatformAgents).mockResolvedValue(paged([
    makePlatformAgent(),
    makePlatformAgent({ tenantId: 'tenant-b', tenantName: 'Globex', agentId: 'agent-b', hostName: 'SQL-02', status: 'Revoked', connectivity: 'offline', platform: 'Linux', osDescription: null, agentVersion: null, protocolVersion: null, capabilityCount: 0, capabilitiesReportedAt: null, lastSeenAt: null }),
  ]))
})

describe('platform global agents list', () => {
  it('has no axe violations on the loaded list', async () => {
    const { container } = renderPlatform(<PlatformAgentsPage />)
    expect(await screen.findByRole('heading', { level: 1, name: 'Yedekleme bilgisayarları' })).toBeInTheDocument()
    expect(await screen.findByRole('link', { name: 'SQL-01' })).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('leads with the computer, its workspace, connection state and last seen, keeping OS, versions and capabilities out of the list', async () => {
    const threeHoursAgo = new Date(Date.now() - 3 * 3_600_000).toISOString()
    vi.mocked(api.getPlatformAgents).mockResolvedValue(paged([
      makePlatformAgent({ lastSeenAt: threeHoursAgo }),
      makePlatformAgent({ tenantId: 'tenant-b', tenantName: 'Globex', agentId: 'agent-b', hostName: 'SQL-02', status: 'Revoked', connectivity: 'offline', lastSeenAt: null }),
    ]))
    renderPlatform(<PlatformAgentsPage />)
    expect(await screen.findByRole('heading', { level: 1, name: 'Yedekleme bilgisayarları' })).toBeInTheDocument()
    const first = (await screen.findByRole('link', { name: 'SQL-01' })).closest('tr')!
    expect(within(first).getByRole('link', { name: 'Acme A.Ş.' })).toHaveAttribute('href', '/platform/tenants/tenant-a')
    expect(screen.getByRole('link', { name: 'SQL-01' })).toHaveAttribute('href', '/platform/tenants/tenant-a/agents/agent-a')
    expect(within(first).getByText('Çevrimiçi')).toBeInTheDocument()
    expect(within(first).getByText('3 saat önce')).toHaveAttribute('title', expect.stringContaining(String(new Date(threeHoursAgo).getFullYear())))
    for (const hidden of ['Windows', 'Windows Server 2025', '1.4.0', 'agent-a', /yetenek/i]) expect(within(first).queryByText(hidden)).not.toBeInTheDocument()

    const second = screen.getByRole('link', { name: 'SQL-02' }).closest('tr')!
    expect(within(second).getByText('İptal edildi')).toBeInTheDocument()
    expect(within(second).getByText('Çevrimdışı')).toBeInTheDocument()
    expect(within(second).getByText('Henüz bağlanmadı')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /iptal|devre dışı bırak/i })).not.toBeInTheDocument()
  })

  it('becomes cards on a phone with the computer, workspace, connection state and last seen', async () => {
    setViewport(false)
    renderPlatform(<PlatformAgentsPage />)
    const card = (await screen.findByRole('link', { name: 'SQL-01' })).closest('li')!
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(within(card).getByRole('link', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(within(card).getByText('Çevrimiçi')).toBeInTheDocument()
    expect(within(card).getByText('Son görülme')).toBeInTheDocument()
    expect(within(card).queryByText('Windows Server 2025')).not.toBeInTheDocument()
  })

  it('passes tenant, connectivity, lifecycle and search filters from the URL to the API', async () => {
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents?tenantId=tenant-a&connectivity=offline&status=Revoked&search=sql&page=2' })
    await screen.findByRole('link', { name: 'SQL-01' })
    expect(api.getPlatformAgents).toHaveBeenCalledWith({ tenantId: 'tenant-a', connectivity: 'offline', status: 'Revoked', search: 'sql', page: 2, pageSize: 25 }, expect.any(AbortSignal))
    expect(screen.getByRole('button', { name: 'Bağlantı: Çevrimdışı' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Kayıt durumu: İptal edildi' })).toBeInTheDocument()
  })

  it('changing a filter updates the URL and resets the page', async () => {
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents?page=2' })
    await screen.findByRole('link', { name: 'SQL-01' })
    await userEvent.click(screen.getAllByRole('button', { name: 'Bağlantı' })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: 'Çevrimiçi' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/agents?connectivity=online'))
    expect(api.getPlatformAgents).toHaveBeenLastCalledWith({ connectivity: 'online', page: 1, pageSize: 25 }, expect.any(AbortSignal))
  })

  it('sends sort changes with the active filter', async () => {
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents?connectivity=online' })
    await screen.findByRole('link', { name: 'SQL-01' })
    fireEvent.click(screen.getByRole('button', { name: /Son görülme/ }))
    await waitFor(() => expect(api.getPlatformAgents).toHaveBeenLastCalledWith({ connectivity: 'online', page: 1, pageSize: 25, sort: 'lastSeenAt', dir: 'desc' }, expect.any(AbortSignal)))
  })

  it('renders the empty state for filters without results', async () => {
    vi.mocked(api.getPlatformAgents).mockResolvedValue(paged([]))
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents?connectivity=unknown' })
    expect(await screen.findByText("Filtrelere uygun bilgisayar bulunamadı.")).toBeInTheDocument()
  })

  it('renders the authorization state for 403', async () => {
    vi.mocked(api.getPlatformAgents).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformAgentsPage />)
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu alan için yetkiniz yok')
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('paginates', async () => {
    vi.mocked(api.getPlatformAgents).mockResolvedValue(paged([makePlatformAgent()], { totalCount: 30 }))
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents' })
    expect(await screen.findByText('1-25 / 30 kayıt')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Önceki' })).toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/agents?page=2'))
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    vi.mocked(api.getPlatformAgents).mockResolvedValue(paged([makePlatformAgent()], { totalCount: 60 }))
    renderPlatform(<PlatformAgentsPage />, { path: '/platform/agents' })
    await screen.findByRole('link', { name: 'SQL-01' })
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
    await waitFor(() => expect(api.getPlatformAgents).toHaveBeenLastCalledWith({ page: 1, pageSize: 50 }, expect.anything()))
  })
})
