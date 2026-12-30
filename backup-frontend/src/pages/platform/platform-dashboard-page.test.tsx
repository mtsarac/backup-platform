import { beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { PlatformDashboardPage } from './platform-dashboard-page'
import * as api from '@/features/platform/api'
import * as storageApi from '@/features/platform/storage/api'
import { usagePage, renderPlatform, paged } from '@/features/platform/test-utils'
import type { PlatformSummary, PlatformTenant } from '@/features/platform/types'
import type { SystemStatus, SystemStatusCertificate } from '@/features/platform/types'
import { changeLanguage as setLanguage } from '@/lib/i18n/runtime'
import { makePlan, makeSubscription } from '@/features/platform/plans/test-fixtures'
import type { StorageUsageRow } from '@/features/storage/types'
import { actionName } from '@/lib/accessible-name'
import { axeViolations } from '@/test/axe'

vi.mock('@/features/platform/api')
vi.mock('@/features/platform/storage/api')

const healthy: PlatformSummary = {
  tenants: 3, users: 7, enabledBackupJobs: 0, failedRunsLast24Hours: 0,
  agents: { total: 10, online: 8, offline: 0, unknown: 0, disabled: 0, revoked: 2 },
}
const unassigned: PlatformTenant = { tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 4, agentCount: 2, enrollmentEnabled: true, planId: null, planName: null }
const certificate = (overrides: Partial<SystemStatusCertificate> = {}): SystemStatusCertificate => ({
  source: 'agent_mtls', state: 'valid', subject: 'Agent mTLS certificates',
  expiresAt: '2026-12-30T10:00:00Z', daysRemaining: 6, warningDays: 7, detail: null, count: 0, ...overrides,
})
const systemStatus: SystemStatus = {
  generatedAt: '2026-12-24T08:00:00Z', areas: [],
  agents: { silent: 0, silentThresholdMinutes: 15 }, certificates: [
    certificate(),
    certificate({ source: 'issuer', subject: 'Agent mTLS issuer', state: 'valid', daysRemaining: 40, warningDays: 30, expiresAt: '2027-02-02T10:00:00Z' }),
    certificate({ source: 'agent_credential', subject: 'Agent credential secrets', state: 'unknown', expiresAt: null, daysRemaining: null, warningDays: 0 }),
  ],
  failedRunsLast24Hours: 0, alerts: [], stoppedDeletions: { copies: 0, tenants: 0, retryable: 0, customers: [] },
}

beforeEach(() => {
  vi.resetAllMocks()
  setLanguage('tr')
  vi.mocked(api.getSummary).mockResolvedValue(healthy)
  vi.mocked(api.getPlatformEncryptionStatus).mockResolvedValue({ platformRecovery: { state: 'configured', keyId: 'k1' } })
  vi.mocked(api.getSystemStatus).mockResolvedValue(systemStatus)
  vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([]))
  vi.mocked(api.getTenants).mockResolvedValue(paged<PlatformTenant>([]))
})

describe('platform recovery key notice', () => {
  const text = /Platform kurtarma anahtarı yapılandırılmamış/
  it('warns when the platform recovery key is not configured', async () => {
    vi.mocked(api.getPlatformEncryptionStatus).mockResolvedValue({ platformRecovery: { state: 'not_configured', keyId: null } })
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText(text)).toBeInTheDocument()
  })
  it('shows the configured key id when it is configured', async () => {
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText('Platform kurtarma anahtarı hazır')).toBeInTheDocument()
    expect(screen.getByText('k1')).toBeInTheDocument()
    expect(screen.queryByText(text)).not.toBeInTheDocument()
  })
  it('reports an unreadable key as unavailable in Turkish and English', async () => {
    vi.mocked(api.getPlatformEncryptionStatus).mockResolvedValue({ platformRecovery: { state: 'unavailable', keyId: null } })
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText('Platform kurtarma anahtarı okunamıyor; yeni şifreli yedekler reddedilir.')).toBeInTheDocument()
    expect(screen.queryByText(text)).not.toBeInTheDocument()
    act(() => setLanguage('en'))
    expect(screen.getByText('The platform recovery key cannot be read; new encrypted backups are refused.')).toBeInTheDocument()
  })
})

describe('platform dashboard status', () => {
  it('reports safe with no attention signals, without inventing rules for revoked computers or no enabled jobs', async () => {
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Güvende'))
    expect(screen.queryByRole('list', { name: 'Dikkat gerektirenler' })).not.toBeInTheDocument()
  })

  it.each([
    ['failed runs', { ...healthy, failedRunsLast24Hours: 1 }, '/platform/audit'],
    ['offline computers', { ...healthy, agents: { ...healthy.agents, offline: 1 } }, '/platform/agents?connectivity=offline'],
    ['unknown connections', { ...healthy, agents: { ...healthy.agents, unknown: 1 } }, '/platform/agents?connectivity=unknown'],
    ['disabled computers', { ...healthy, agents: { ...healthy.agents, disabled: 1 } }, '/platform/agents?status=Disabled'],
  ] as const)('reports attention for %s alone and links to the existing destination', async (_rule, summary, href) => {
    vi.mocked(api.getSystemStatus).mockResolvedValue(undefined as never)
    vi.mocked(api.getSummary).mockResolvedValue(summary)
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Dikkat'))
    const items = screen.getByRole('list', { name: 'Dikkat gerektirenler' })
    expect(within(items).getAllByRole('listitem')).toHaveLength(1)
    expect(within(items).getByRole('link')).toHaveAttribute('href', href)
  })

  it('lists every attention item in the existing rule order, never hiding one', async () => {
    vi.mocked(api.getSystemStatus).mockResolvedValue(undefined as never)
    vi.mocked(api.getSummary).mockResolvedValue({ ...healthy, failedRunsLast24Hours: 4, agents: { ...healthy.agents, offline: 2, unknown: 1, disabled: 1 } })
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Dikkat'))
    const items = screen.getByRole('list', { name: 'Dikkat gerektirenler' })
    expect(within(items).getAllByRole('listitem')).toHaveLength(4)
    expect(within(items).getAllByRole('link').map(link => link.getAttribute('href'))).toEqual([
      '/platform/audit', '/platform/agents?connectivity=offline', '/platform/agents?connectivity=unknown', '/platform/agents?status=Disabled',
    ])
    expect(within(items).getAllByRole('link').every(link => link.textContent?.trim())).toBe(true)
  })

  it('has no axe violations with every attention item listed', async () => {
    vi.mocked(api.getSummary).mockResolvedValue({ ...healthy, failedRunsLast24Hours: 4, agents: { ...healthy.agents, offline: 2, unknown: 1, disabled: 1 } })
    const { container } = renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Dikkat'))
    expect(await axeViolations(container)).toEqual([])
  })

  it('gives both status lines the same badge and text treatment', async () => {
    renderPlatform(<PlatformDashboardPage />)
    const recovery = (await screen.findByText('Platform kurtarma anahtarı hazır')).closest('p') as HTMLElement
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Güvende'))
    const attention = screen.getByRole('status')
    expect(recovery.className).toBe(attention.className)
    expect(recovery.querySelector('[data-variant]')).not.toBeNull()
    expect(attention.querySelector('[data-variant]')).not.toBeNull()
    expect(screen.getByText(/Platform kurtarma anahtarı kimliği/).className).toBe(within(attention).getByRole('heading', { level: 2 }).className)
  })
})

describe('stat cards', () => {
  it.each([
    ['Çalışma alanları', '/platform/tenants'],
    ['Kullanıcılar', '/platform/users'],
    ['Yedekleme bilgisayarları', '/platform/agents'],
  ])('links the %s card to its list, pointer cursor and keyboard focus included', async (label, href) => {
    renderPlatform(<PlatformDashboardPage />)
    const card = await screen.findByRole('link', { name: new RegExp(label) })
    expect(card).toHaveAttribute('href', href)
    expect(card).toHaveClass('cursor-pointer')
    expect(card).not.toHaveClass('h-full')
    card.focus()
    expect(card).toHaveFocus()
  })

  it('keeps every card in the row stretched, with a hint or without one', async () => {
    renderPlatform(<PlatformDashboardPage />)
    const grid = (await screen.findByRole('link', { name: /Çalışma alanları/ })).parentElement as HTMLElement
    expect(grid).toHaveClass('grid')
    expect(grid.className).not.toMatch(/\bitems-start\b/)
    expect(Array.from(grid.children)).toHaveLength(4)
  })

  it('puts label and icon on top, the large value under them and the agents hint last', async () => {
    renderPlatform(<PlatformDashboardPage />)
    const card = await screen.findByRole('link', { name: /Yedekleme bilgisayarları/ })
    const label = within(card).getByText('Yedekleme bilgisayarları')
    const value = within(card).getByText('10', { exact: true })
    const hint = within(card).getByText(/çevrimiçi/)
    expect(label.compareDocumentPosition(value)).toBe(Node.DOCUMENT_POSITION_FOLLOWING)
    expect(value.compareDocumentPosition(hint)).toBe(Node.DOCUMENT_POSITION_FOLLOWING)
    expect(value).toHaveClass('text-3xl')
    expect(card.querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
    expect(label.compareDocumentPosition(card.querySelector('svg')!)).toBe(Node.DOCUMENT_POSITION_FOLLOWING)
  })

  it('keeps the enabled jobs card linkless because no platform job list exists', async () => {
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText('Etkin yedekleme işleri')).toBeVisible()
    expect(screen.queryByRole('link', { name: /Etkin yedekleme işleri/ })).not.toBeInTheDocument()
  })
})

describe('unassigned workspaces', () => {
  it('lists workspaces without a plan through the shared paged table', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([unassigned], { totalCount: 60 }))
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=unassigned', route: '/platform' })
    const section = await screen.findByRole('tabpanel')
    expect(await within(section).findByRole('link', { name: 'Acme A.Ş.' })).toHaveAttribute('href', '/platform/tenants/tenant-a')
    expect(api.getTenants).toHaveBeenCalledWith({ unassigned: true, page: 1, pageSize: 25 }, expect.any(AbortSignal))
    expect(within(section).getByText('1-25 / 60 kayıt')).toBeInTheDocument()
  })

  it('shows an empty state when every workspace has a plan', async () => {
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=unassigned', route: '/platform' })
    expect(await screen.findByText('Plan atanmamış çalışma alanı yok.')).toBeInTheDocument()
  })
  it('assigns a plan from the row and drops it from the list', async () => {
    vi.mocked(api.getTenants).mockResolvedValueOnce(paged([unassigned])).mockResolvedValue(paged<PlatformTenant>([]))
    vi.mocked(api.getPlans).mockResolvedValue(paged([makePlan({ planId: 'plan-ten', name: 'Kurumsal 10' })]))
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({
      outcome: 'assigned', subscription: makeSubscription({ tenantId: 'tenant-a', planId: 'plan-ten', planName: 'Kurumsal 10' }), previousSubscriptionId: null,
    })
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=unassigned', route: '/platform' })
    const section = await screen.findByRole('tabpanel')
    await within(section).findByRole('link', { name: 'Acme A.Ş.' })
    await userEvent.click(within(section).getByRole('button', { name: actionName('İşlemler', 'Acme A.Ş.') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Plan ata' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    fireEvent.click(await screen.findByRole('option', { name: /Kurumsal 10/ }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-a', { planId: 'plan-ten' }))
    expect(await screen.findByText('Plan atanmamış çalışma alanı yok.')).toBeInTheDocument()
  })
})


describe('overview tabs', () => {
  it('shows one topic at a time and keeps it in the URL', async () => {
    renderPlatform(<PlatformDashboardPage />)
    expect(screen.getAllByRole('tab').map(tab => tab.textContent)).toEqual(['Özet', 'Kapasite', 'Plansız çalışma alanları', 'Sertifikalar'])
    expect(await screen.findByRole('link', { name: /Kullanıcılar/ })).toBeInTheDocument()
    expect(storageApi.getStorageUsage).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('tab', { name: 'Kapasite' }))
    expect(await screen.findByRole('region', { name: 'Depolama kullanımı' })).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: /Kullanıcılar/ })).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })
})

describe('storage usage', () => {
  const usageRow: StorageUsageRow = {
    tenantId: 'tenant-a', tenantName: 'Acme A.Ş.', plan: null, subscriptionStatus: 'Active', limitBytes: 10_000_000_000,
    unlimited: false, usedBytes: 5_000_000_000, reservedBytes: 0, remainingBytes: 5_000_000_000, state: 'Warning',
    warningThreshold: 80, criticalThreshold: 95, accountingMode: 'LogicalArtifactBytes',
    newBackupsAllowed: true, denialCode: null, policy: { policyId: 'policy-1', key: 'default', version: 1 },
    hasUsage: true, usageCurrent: true, calculatedAt: '2026-10-08T12:00:00Z',
  }
  it('uses the shared table with search, quota filter, sort and paging', async () => {
    vi.mocked(storageApi.getStorageUsage).mockImplementation(async filters => filters.quotaState === 'Warning'
      ? usagePage([usageRow], { totalCount: 60, pageSize: 3 })
      : usagePage([{ ...usageRow, state: 'Normal' }], { totalCount: 60, pageSize: 3 }))
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=capacity', route: '/platform' })
    const section = await screen.findByRole('region', { name: 'Depolama kullanımı' })
    expect(await within(section).findByRole('link', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ page: 1, pageSize: 3 }, expect.any(AbortSignal))
    expect(within(section).getByText('1-3 / 60 kayıt')).toBeInTheDocument()
    await userEvent.click(within(section).getByRole('button', { name: /Kullanılan/ }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ page: 1, pageSize: 3, sort: 'used', dir: 'desc' }, expect.any(AbortSignal)))
    await userEvent.click(within(section).getByRole('button', { name: /^Kota durumu: Tümü/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Alan azalıyor' }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ page: 1, pageSize: 3, sort: 'used', dir: 'desc', quotaState: 'Warning' }, expect.any(AbortSignal)))
    await userEvent.type(within(section).getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'acme')
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith(expect.objectContaining({ search: 'acme', page: 1, pageSize: 3 }), expect.any(AbortSignal)))
    await userEvent.click(within(section).getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith(expect.objectContaining({ search: 'acme', page: 2, pageSize: 3 }), expect.any(AbortSignal)))
  })
})

describe('system status snapshot', () => {
  it('shows one calm line with the time of the check when nothing is wrong', async () => {
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText('Her şey yolunda')).toBeVisible()
    const status = screen.getByRole('status')
    expect(status).toHaveTextContent('24 Ara 2026')
    expect(screen.queryByRole('list', { name: 'Dikkat gerektirenler' })).not.toBeInTheDocument()
  })

  it('shows a placeholder while loading and never claims everything is fine', async () => {
    vi.mocked(api.getSystemStatus).mockReturnValue(new Promise(() => {}))
    renderPlatform(<PlatformDashboardPage />)
    await screen.findByText('Platform kurtarma anahtarı hazır')
    expect(screen.queryByText('Her şey yolunda')).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('names the failed status with a retry and keeps known items when the snapshot cannot be loaded', async () => {
    vi.mocked(api.getSystemStatus).mockRejectedValue(new Error('network down'))
    vi.mocked(api.getSummary).mockResolvedValue({ ...healthy, failedRunsLast24Hours: 1 })
    renderPlatform(<PlatformDashboardPage />)
    expect(await screen.findByText('Sistem durumu alınamadı')).toBeVisible()
    expect(screen.getByRole('button', { name: 'Yeniden dene' })).toBeVisible()
    expect(screen.getByRole('list', { name: 'Dikkat gerektirenler' })).toHaveTextContent('Son 24 saatte 1')
    expect(screen.queryByText('Her şey yolunda')).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('extends the attention list with plain text, deduplicated signals and real routes', async () => {
    vi.mocked(api.getSystemStatus).mockResolvedValue({
      ...systemStatus,
      areas: [{
        id: 'area-1', name: 'Ana disk', enabled: true, sharedVolume: true, state: 'Warning',
        capacity: { totalBytes: 1000, usedBytes: 850, freeBytes: 150, allocatableBytes: 100, reservedFreeBytes: 50, available: true, unavailableReason: null },
      }],
      agents: { silent: 3, silentThresholdMinutes: 15 },
      failedRunsLast24Hours: 2,
      certificates: [certificate({ state: 'expiring', source: 'agent_mtls', subject: 'Agent mTLS certificates', daysRemaining: 2 })],
      alerts: [{ key: 'area:area-1:capacity', kind: 'AreaCapacity', subject: 'Ana disk', severity: 'Warning', state: 'Active', firstSeenAt: '2026-12-24T08:00:00Z', lastNotifiedAt: null, suppressedCount: 0 }],
    })
    vi.mocked(api.getSummary).mockResolvedValue({ ...healthy, agents: { ...healthy.agents, offline: 3 } })
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('4 konu ilgi bekliyor'))
    const list = within(screen.getByRole('list', { name: 'Dikkat gerektirenler' }))
    expect(list.getAllByRole('link').map(link => link.getAttribute('href'))).toEqual([
      '/platform/storage/areas', '/platform/agents?connectivity=offline', '/platform/audit', '/platform?tab=certificates',
    ])
    expect(list.getByText(/Ana disk/)).toBeVisible()
    expect(list.getByText(/ortak birim/)).toBeVisible()
    expect(list.getByText(/15 dakikadan uzun süredir sessiz/)).toBeVisible()
    expect(list.getByText(/Son 24 saatte 2/)).toBeVisible()
    expect(list.getByText('Bilgisayar sertifikaları (mTLS): 2 gün sonra doluyor')).toBeVisible()
    expect(list.queryByText(/Agent mTLS certificates/)).not.toBeInTheDocument()
    expect(list.queryByText(/çevrimdışı/)).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows stopped deletions only when they are not zero and links to the filtered customer list', async () => {
    vi.mocked(api.getSystemStatus).mockResolvedValue({
      ...systemStatus,
      stoppedDeletions: {
        copies: 7, tenants: 2, retryable: 7,
        customers: [
          { tenantId: 'tenant-a', name: 'Acme A.Ş.', copies: 5 },
          { tenantId: 'tenant-b', name: 'Contoso', copies: 2 },
        ],
      },
      alerts: [
        { key: 'deletions:stopped', kind: 'DeletionStopped', subject: 'Stopped deletions', severity: 'Critical', state: 'Active', firstSeenAt: '2026-12-24T08:00:00Z', lastNotifiedAt: null, suppressedCount: 0 },
      ],
    })
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Acil'))
    const list = within(screen.getByRole('list', { name: 'Dikkat gerektirenler' }))
    expect(list.getAllByRole('listitem')).toHaveLength(1)
    expect(list.getByText('Duran silmeler: 7')).toBeVisible()
    expect(list.getByRole('link')).toHaveAttribute('href', '/platform/tenants?stoppedDeletions=true')
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('skips disabled areas, uses the highest level in the header and lists only uncovered conditions', async () => {
    vi.mocked(api.getSystemStatus).mockResolvedValue({
      ...systemStatus,
      areas: [
        { id: 'area-1', name: 'Ana disk', enabled: true, sharedVolume: false, state: 'Critical',
          capacity: { totalBytes: 1000, usedBytes: 950, freeBytes: 50, allocatableBytes: 0, reservedFreeBytes: 0, available: true, unavailableReason: null } },
        { id: 'area-2', name: 'Yedek disk', enabled: false, sharedVolume: false, state: 'CapacityUnavailable',
          capacity: { totalBytes: null, usedBytes: null, freeBytes: null, allocatableBytes: 0, reservedFreeBytes: 0, available: false, unavailableReason: null } },
      ],
      certificates: [certificate({ state: 'expired', source: 'agent_mtls', subject: 'Agent mTLS certificates', expiresAt: '2026-12-20T10:00:00Z', daysRemaining: -4 })],
      alerts: [
        { key: 'area:area-1:capacity', kind: 'AreaCapacity', subject: 'Ana disk', severity: 'Critical', state: 'Active', firstSeenAt: '2026-12-24T08:00:00Z', lastNotifiedAt: null, suppressedCount: 0 },
        { key: 'area:area-2:capacity', kind: 'AreaCapacity', subject: 'Yedek disk', severity: 'Critical', state: 'Active', firstSeenAt: '2026-12-24T08:00:00Z', lastNotifiedAt: null, suppressedCount: 0 },
        { key: 'certificate:agent_credential:expiry', kind: 'CertificateExpiry', subject: 'Agent credential secrets', severity: 'Warning', state: 'Active', firstSeenAt: '2026-12-24T08:00:00Z', lastNotifiedAt: null, suppressedCount: 0 },
      ],
    })
    renderPlatform(<PlatformDashboardPage />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Acil'))
    expect(screen.getByRole('status')).toHaveTextContent('3 konu ilgi bekliyor')
    const list = within(screen.getByRole('list', { name: 'Dikkat gerektirenler' }))
    expect(list.getAllByRole('link').map(link => link.getAttribute('href'))).toEqual([
      '/platform/storage/areas', '/platform?tab=certificates', '/platform?tab=certificates',
    ])
    expect(list.queryByText(/Yedek disk/)).not.toBeInTheDocument()
    expect(list.getByText('Bilgisayar sertifikaları (mTLS): süresi doldu')).toBeVisible()
    expect(list.getByText('Kimlik bilgisi gizli anahtarı: durumu bilinmiyor')).toBeVisible()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows certificates with distinct unknown, expired and unreachable texts and omits public HTTPS when unset', async () => {
    vi.mocked(api.getSystemStatus).mockResolvedValue({
      ...systemStatus,
      certificates: [
        certificate({ source: 'agent_mtls', state: 'expired', subject: 'Agent mTLS certificates', expiresAt: '2026-12-20T10:00:00Z', daysRemaining: -4 }),
        certificate({ source: 'issuer', state: 'unknown', subject: 'Agent mTLS issuer', expiresAt: null, daysRemaining: null }),
        certificate({ source: 'agent_credential', state: 'valid', subject: 'Agent credential secrets', expiresAt: '2026-12-30T10:00:00Z', daysRemaining: 6 }),
      ],
    })
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=certificates', route: '/platform' })
    const section = await screen.findByRole('region', { name: 'Sertifikalar' })
    expect(await within(section).findByText('Süresi doldu')).toBeVisible()
    expect(section.querySelectorAll('dt')).toHaveLength(3)
    expect(within(section).getByText('Bilinmiyor')).toBeVisible()
    expect(within(section).getByText('Geçerli')).toBeVisible()
    expect(within(section).queryByText('Ulaşılamadı')).not.toBeInTheDocument()
    expect(within(section).queryByText(/Genel HTTPS/)).not.toBeInTheDocument()
    expect(within(section).queryByText(/Agent mTLS|Agent credential/)).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows only informative public HTTPS host and issuer names, with English copy', async () => {
    setLanguage('en')
    vi.mocked(api.getSystemStatus).mockResolvedValue({
      ...systemStatus,
      certificates: [...systemStatus.certificates,
        certificate({ source: 'public_https', state: 'unreachable', subject: 'https://backup.example.test/health', expiresAt: null, daysRemaining: null }),
        certificate({ source: 'issuer', state: 'valid', subject: 'Example Corp Issuing CA', expiresAt: '2027-02-02T10:00:00Z', daysRemaining: 40, warningDays: 30 })],
    })
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=certificates', route: '/platform' })
    const section = await screen.findByRole('region', { name: 'Certificates' })
    expect(await within(section).findByText('Unreachable')).toBeVisible()
    expect(within(section).getByText('backup.example.test')).toBeVisible()
    expect(within(section).getByText('Example Corp Issuing CA')).toBeVisible()
    expect(within(section).queryByText('Agent mTLS certificates')).not.toBeInTheDocument()
    expect(within(section).queryByText('Agent credential secrets')).not.toBeInTheDocument()
    expect(within(section).getByText('Unknown')).toBeVisible()
    expect(await axeViolations(document.body)).toEqual([])
    setLanguage('tr')
  })

  it('offers a retry in the certificates tab when the status cannot be loaded', async () => {
    vi.mocked(api.getSystemStatus).mockRejectedValue(new Error('network down'))
    renderPlatform(<PlatformDashboardPage />, { path: '/platform?tab=certificates', route: '/platform' })
    expect(await screen.findByRole('button', { name: 'Yeniden dene' })).toBeVisible()
    expect(await axeViolations(document.body)).toEqual([])
  })
})
