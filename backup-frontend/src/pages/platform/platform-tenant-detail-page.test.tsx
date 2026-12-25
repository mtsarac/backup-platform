import { beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as api from '@/features/platform/api'
import * as encryptionApi from '@/features/artifact-encryption/api'
import * as storageApi from '@/features/platform/storage/api'
import { makeTenantEncryption } from '@/features/artifact-encryption/test-fixtures'
import * as connectionApi from '@/features/storage-connections/api'
import { catalog, makeConnection, makeManaged, noPermissions } from '@/features/storage-connections/test-fixtures'
import { paged, renderPlatform } from '@/features/platform/test-utils'
import type { PagedResult, PlatformAuditEntry, PlatformMembership, PlatformTenantDetail, PlatformUser } from '@/features/platform/types'
import { ApiError } from '@/lib/api/client'
import { PlatformTenantDetailPage } from './platform-tenant-detail-page'
import { setViewport, setViewportWidth } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { actionName } from '@/lib/accessible-name'

vi.mock('@/features/platform/api')
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/artifact-encryption/api')
vi.mock('@/features/platform/storage/api')
import type { StorageArea, WorkspaceMove } from '@/features/platform/storage/api'

const tenant: PlatformTenantDetail = { tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 2, enabledBackupJobs: 5, agents: { total: 4, online: 2, offline: 1, unknown: 0, disabled: 1, revoked: 0 }, enrollment: { enabled: true, changedAt: '2026-10-05T09:00:00Z' } }
const ayse: PlatformMembership = { userId: 'user-1', displayName: 'Ayşe Yılmaz', loginIdentifier: 'ayse' }
const can: PlatformMembership = { userId: 'user-2', displayName: 'Can Demir', loginIdentifier: null }
const users: PlatformUser[] = [
  { userId: 'user-3', displayName: 'Deniz Kaya', username: 'deniz', email: 'deniz@example.com', role: 'UserAdmin', membershipCount: 0, isDisabled: false, isManuallyDisabled: false, isNoMembershipDisabled: false, manualDisableReason: null, deletionRequestedAt: null },
  { userId: 'user-4', displayName: 'Root', username: 'root', email: 'root@example.com', role: 'PlatformAdmin', membershipCount: 0, isDisabled: false, isManuallyDisabled: false, isNoMembershipDisabled: false, manualDisableReason: null, deletionRequestedAt: null },
]
const audit: PlatformAuditEntry = { id: 'audit-1', at: '2026-10-06T08:00:00Z', actorUserId: 'admin-id', actorDisplayName: 'Platform Operatörü', actorKind: 'PlatformAdmin', action: 'membership.role_changed', tenantId: 'tenant-a', tenantName: 'Acme A.Ş.', targetType: 'Membership', targetId: 'user-1', details: { role: 'Admin', changed: true, note: null } }

function mount(tab = '') {
  return renderPlatform(<PlatformTenantDetailPage />, { path: `/platform/tenants/tenant-a${tab ? `?tab=${tab}` : ''}`, route: '/platform/tenants/:tenantId' })
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getTenant).mockResolvedValue(tenant)
  vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: null, deleted: 0, waiting: 0, stopped: 0, retryable: 0, unverified: 0 })
  vi.mocked(api.getMemberships).mockResolvedValue(paged([ayse, can]))
  vi.mocked(api.getUsers).mockResolvedValue(paged(users))
  vi.mocked(api.getAudit).mockResolvedValue(paged([audit]))
  vi.mocked(api.getTenantSubscription).mockResolvedValue({ tenantId: 'tenant-a', subscription: null })
  vi.mocked(connectionApi.getPlatformTenantConnections).mockResolvedValue({ items: [] })
  vi.mocked(connectionApi.getPlatformProviders).mockResolvedValue({ items: catalog })
  vi.mocked(encryptionApi.getWrapKeys).mockResolvedValue({ items: [] })
  vi.mocked(encryptionApi.getTenantEncryption).mockRejectedValue(new ApiError(403))
  vi.mocked(storageApi.getPlatformTenantQuota).mockRejectedValue(new ApiError(503))
  vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [] })
})

function resizableViewport() {
  let width = 1440
  const listeners = new Set<() => void>()
  window.matchMedia = ((query: string) => ({
    get matches() { const minimum = /min-width:\s*(\d+)px/.exec(query); return !minimum || width >= Number(minimum[1]) },
    media: query, onchange: null,
    addEventListener: (_: string, listener: () => void) => listeners.add(listener), removeEventListener: (_: string, listener: () => void) => listeners.delete(listener),
    addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia
  return (next: number) => act(() => { width = next; for (const listener of listeners) listener() })
}

async function pickUser(name: string) {
  await userEvent.click(screen.getByRole('combobox', { name: 'Kullanıcı' }))
  await userEvent.click(await screen.findByRole('option', { name }))
}

describe('platform tenant detail', () => {
  it('shows tenant information without any mutation on small screens', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByRole('heading', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(screen.queryByLabelText('Ad')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Çalışma alanını sil' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('tab', { name: 'Kişiler' }))
    expect(await screen.findByText('Ayşe Yılmaz')).toBeInTheDocument()
    expect(screen.getByText('Can Demir')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Üye ekle' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('tab', { name: 'Yedekleme bilgisayarları' }))
    expect(await screen.findByText('Yedekleme bilgisayarlarının durumu')).toBeInTheDocument()
    expect(screen.queryByRole('switch')).not.toBeInTheDocument()
  })

  it('has no accessibility violations on the people tab', async () => {
    const { container } = mount('people')
    await screen.findByText('Ayşe Yılmaz')
    expect(await axeViolations(container)).toEqual([])
  })

  it('keeps member rows at the control target with a compact row-action trigger', async () => {
    setViewport(true)
    mount('people')
    await screen.findByText('Ayşe Yılmaz')
    const rows = screen.getAllByRole('row').filter((row) => within(row).queryByText('Ayşe Yılmaz') || within(row).queryByText('Can Demir'))
    expect(rows).toHaveLength(2)
    for (const row of rows) {
      expect(row).toHaveClass('h-control')
      for (const cell of within(row).getAllByRole('cell')) expect(cell).toHaveClass('h-control', cell.classList.contains('sticky') ? 'py-0' : 'py-1.5')
      const trigger = within(row).getByRole('button', { name: /İşlemler/ })
      expect(trigger.className).toContain('min-h-control')
      expect(trigger.className).toContain('min-w-control')
      expect(trigger.className).not.toContain('size-6')
    }
  })

  it('has no accessibility violations on the summary and computers tabs and renders recent audit without warning badges', async () => {
    const summaryView = mount('summary')
    await screen.findByText('Üyelik rolü değiştirildi')
    expect(screen.getByText('Platform yöneticisi')).not.toHaveClass('text-warning')
    expect(await axeViolations(summaryView.container)).toEqual([])
    summaryView.unmount()

    const computersView = mount('computers')
    await screen.findByRole('switch')
    expect(await axeViolations(computersView.container)).toEqual([])
  })

  it('searches and sorts members with the member page key', async () => {
    renderPlatform(<PlatformTenantDetailPage />, { path: '/platform/tenants/tenant-a?tab=people&members-page=2', route: '/platform/tenants/:tenantId' })
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Üye ara' }), 'ayse')
    await waitFor(() => expect(api.getMemberships).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, search: 'ayse' }, expect.any(AbortSignal)))
    await userEvent.click(screen.getByRole('button', { name: /Kullanıcı adı/ }))
    await waitFor(() => expect(api.getMemberships).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, search: 'ayse', sort: 'username', dir: 'asc' }, expect.any(AbortSignal)))
  })

  it('keeps each tab\'s own search, sort and page in the URL when the tab changes', async () => {
    vi.mocked(encryptionApi.getWrapKeys).mockResolvedValue({ items: [{ version: 1, keyId: 'wrap-1', state: 'Active', artifactCount: 1, createdAt: '2026-10-20T10:00:00Z' }] })
    renderPlatform(<PlatformTenantDetailPage />, { path: '/platform/tenants/tenant-a?tab=people&members-search=ayse&members-sort=username&members-dir=desc', route: '/platform/tenants/:tenantId' })
    await screen.findByText('Ayşe Yılmaz')
    expect(api.getMemberships).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, search: 'ayse', sort: 'username', dir: 'desc' }, expect.any(AbortSignal))

    await userEvent.click(screen.getByRole('tab', { name: 'Güvenlik' }))
    await userEvent.click(await screen.findByRole('button', { name: actionName('Yönet', 'Şifreleme anahtarları') }))
    await screen.findByRole('button', { name: 'Oluşturulma' })
    expect(screen.getByTestId('location')).toHaveTextContent('tab=security')
    expect(screen.getByTestId('location')).toHaveTextContent('members-search=ayse&members-sort=username&members-dir=desc')

    await userEvent.click(screen.getByRole('button', { name: 'Oluşturulma' }))
    expect(screen.getByTestId('location')).toHaveTextContent('keys-sort=created')
    expect(screen.getByTestId('location')).not.toHaveTextContent(/[?&]sort=/)

    await userEvent.click(screen.getByRole('tab', { name: 'Kişiler' }))
    await waitFor(() => expect(api.getMemberships).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, search: 'ayse', sort: 'username', dir: 'desc' }, expect.any(AbortSignal)))
    expect(screen.getByRole('searchbox', { name: 'Üye ara' })).toHaveValue('ayse')
  })

  it('links each summary stat card to its matching list or tab', async () => {
    mount()
    await screen.findByRole('heading', { name: 'Acme A.Ş.' })
    expect(await screen.findByRole('link', { name: /Kişiler/ })).toHaveAttribute('href', '/platform/tenants/tenant-a?tab=people')
    expect(screen.getByRole('link', { name: /Yedekleme bilgisayarları 4/ })).toHaveAttribute('href', '/platform/agents?tenantId=tenant-a')
    expect(screen.getByRole('link', { name: /Etkin yedekleme işleri/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs')
  })

  it('offers one action to add the first member', async () => {
    vi.mocked(api.getMemberships).mockResolvedValue(paged([]))
    mount('people')
    expect(await screen.findByText("Bu çalışma alanının henüz üyesi yok.")).toBeInTheDocument()
    expect(screen.queryByText('Kayıt bulunamadı.')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'İlk üyeyi ekle' }))
    expect(screen.getByRole('searchbox', { name: 'Kullanıcı ara' })).toHaveFocus()
  })

  it('keeps active keys non-retirable, retirees in a trailing menu, and recovery removal name-confirmed in security', async () => {
    vi.mocked(encryptionApi.getTenantEncryption).mockResolvedValue(makeTenantEncryption({
      tenantRecovery: { keyId: 'tenant-recovery-id', keyVersion: 2, createdAt: '2026-10-19T10:00:00Z' },
    }))
    vi.mocked(encryptionApi.getWrapKeys).mockResolvedValue({ items: [
      { version: 2, keyId: 'active-wrap-id', state: 'Active', artifactCount: 3, createdAt: '2026-10-20T10:00:00Z' },
      { version: 1, keyId: 'prev-wrap-id', state: 'DecryptOnly', artifactCount: 2, createdAt: '2026-10-18T10:00:00Z' },
    ] })
    vi.mocked(encryptionApi.removeTenantRecoveryKey).mockResolvedValue(undefined)
    const { container } = mount('security')
    await userEvent.click(await screen.findByRole('button', { name: actionName('Yönet', 'Şifreleme anahtarları') }))
    expect(screen.queryByText('Çalışma alanı kurtarma anahtarı')).not.toBeInTheDocument()
    expect(screen.getByText('Etkin anahtar önce döndürülmelidir.')).toBeInTheDocument()
    const keysTable = await screen.findByRole('table', { name: 'Şifreleme anahtarları' })
    const keyMenus = within(keysTable).getAllByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') })
    await userEvent.click(keyMenus[0]!)
    expect(await screen.findByRole('menu')).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Emekli et' })).not.toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument())
    await userEvent.click(keyMenus[1]!)
    expect(await screen.findByRole('menuitem', { name: 'Emekli et' })).toBeEnabled()
    expect(await axeViolations(container)).toEqual([])
    expect(api.getMemberships).not.toHaveBeenCalled()
    expect(api.getAudit).not.toHaveBeenCalled()
    expect(connectionApi.getPlatformTenantConnections).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await userEvent.click(await screen.findByRole('button', { name: actionName('Değiştir', 'Çalışma alanı kurtarma anahtarı') }))
    expect(screen.queryByRole('table', { name: 'Şifreleme anahtarları' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByText('Gelişmiş'))
    const field = await screen.findByRole('textbox', { name: 'Genel anahtar (PEM)' })
    expect(screen.getByText(/en az 4096 bit/)).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
    fireEvent.change(field, { target: { value: 'accidental PRIVATE KEY input' } })
    await userEvent.click(screen.getByRole('button', { name: 'Anahtarı değiştir' }))
    expect(encryptionApi.setTenantRecoveryKey).not.toHaveBeenCalled()
    expect(field).toHaveValue('')
    expect(await screen.findByText(/Özel anahtar kabul edilmez/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Anahtarı kaldır' }))
    const dialog = within(await screen.findByRole('alertdialog'))
    const confirm = dialog.getByRole('button', { name: 'Kaldır' })
    expect(confirm).toBeDisabled()
    expect(encryptionApi.removeTenantRecoveryKey).not.toHaveBeenCalled()
    await userEvent.type(dialog.getByRole('textbox'), tenant.name)
    await userEvent.click(confirm)
    await waitFor(() => expect(encryptionApi.removeTenantRecoveryKey).toHaveBeenCalledWith('tenant-a'))
  })

  it('renders security wrap keys and recovery standing read-only on mobile without axe violations', async () => {
    setViewport(false)
    vi.mocked(encryptionApi.getTenantEncryption).mockResolvedValue(makeTenantEncryption({
      tenantRecovery: { keyId: 'tenant-recovery-id', keyVersion: 2, createdAt: '2026-10-19T10:00:00Z' },
    }))
    vi.mocked(encryptionApi.getWrapKeys).mockResolvedValue({ items: [
      { version: 2, keyId: 'active-wrap-id', state: 'Active', artifactCount: 3, createdAt: '2026-10-20T10:00:00Z' },
      { version: 1, keyId: 'prev-wrap-id', state: 'DecryptOnly', artifactCount: 2, createdAt: '2026-10-18T10:00:00Z' },
    ] })
    const { container } = mount('security')
    expect(await screen.findByText('Kurtarma anahtarı eklenmiş')).toBeInTheDocument()
    expect(screen.getByText(/Platform kurtarma anahtarı hazır/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Değiştir/ })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: actionName('Yönet', 'Şifreleme anahtarları') }))
    expect(await screen.findByText('Etkin anahtar')).toBeInTheDocument()
    expect(screen.getByText('Önceki anahtar')).toBeInTheDocument()
    expect(screen.queryByRole('columnheader', { name: 'İşlemler' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Anahtarı döndür|Emekli et|İşlemler|Anahtarı kaldır|Anahtarı değiştir|Anahtarı kaydet/ })).not.toBeInTheDocument()
    expect(screen.queryByText('Gelişmiş')).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('opens on the deletion tab while the tenant is being deleted and links to it from the summary', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', deleted: 0, waiting: 1, stopped: 0, retryable: 0, unverified: 0 })
    vi.mocked(api.getTenantDeletionReplicas).mockResolvedValue(paged([]))
    mount()
    expect(await screen.findByRole('tab', { name: 'Silme' })).toHaveAttribute('aria-selected', 'true')
    await userEvent.click(screen.getByRole('tab', { name: 'Özet' }))
    await userEvent.click(await screen.findByRole('link', { name: 'Silme durumunu aç' }))
    expect(screen.getByRole('tab', { name: 'Silme' })).toHaveAttribute('aria-selected', 'true')
  })

  it('exposes seven URL-addressable sections and loads only the active section', async () => {
    vi.mocked(encryptionApi.getWrapKeys).mockResolvedValue({ items: [] })
    vi.mocked(encryptionApi.getTenantEncryption).mockRejectedValue(new ApiError(403))
    mount()
    await screen.findByRole('heading', { name: tenant.name })
    expect(screen.getAllByRole('tab').map(tab => tab.textContent)).toEqual(['Özet', 'Kişiler', 'Abonelik', 'Depolama', 'Depolama bağlantıları', 'Yedekleme bilgisayarları', 'Güvenlik'])
    expect(api.getMemberships).not.toHaveBeenCalled()
    expect(api.getTenantSubscription).not.toHaveBeenCalled()
    expect(connectionApi.getPlatformTenantConnections).not.toHaveBeenCalled()
    expect(storageApi.getPlatformTenantQuota).not.toHaveBeenCalled()
    expect(encryptionApi.getWrapKeys).not.toHaveBeenCalled()
    expect(encryptionApi.getTenantEncryption).not.toHaveBeenCalled()

    await userEvent.click(screen.getByRole('tab', { name: 'Kişiler' }))
    expect(await screen.findByText('Ayşe Yılmaz')).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=people')
    expect(encryptionApi.getWrapKeys).not.toHaveBeenCalled()

    await userEvent.click(screen.getByRole('tab', { name: 'Abonelik' }))
    expect(await screen.findByRole('button', { name: 'Plan ata' })).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=subscription')
    expect(connectionApi.getPlatformTenantConnections).not.toHaveBeenCalled()

    await userEvent.click(screen.getByRole('tab', { name: 'Depolama' }))
    await waitFor(() => expect(storageApi.getPlatformTenantQuota).toHaveBeenCalled())
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=storage')
    expect(connectionApi.getPlatformTenantConnections).not.toHaveBeenCalled()
    expect(screen.queryByRole('switch')).not.toBeInTheDocument()

    await userEvent.click(screen.getByRole('tab', { name: 'Depolama bağlantıları' }))
    await waitFor(() => expect(connectionApi.getPlatformTenantConnections).toHaveBeenCalled())
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=storageConnections')

    await userEvent.click(screen.getByRole('tab', { name: 'Yedekleme bilgisayarları' }))
    expect(await screen.findByRole('switch')).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=computers')

    await userEvent.click(screen.getByRole('tab', { name: 'Güvenlik' }))
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=security')
    await waitFor(() => expect(encryptionApi.getTenantEncryption).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal)))
    expect(encryptionApi.getWrapKeys).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal))
    expect(await screen.findByText('Bu alan için yetkiniz yok')).toBeInTheDocument()
    expect(screen.getByText(/yalnızca bu çalışma alanının üyeleri/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Anahtarı kaydet' })).not.toBeInTheDocument()

    await userEvent.click(screen.getByRole('tab', { name: 'Özet' }))
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=summary')
  })

  it('manages the plan only on the subscription tab and the quota only on the storage tab', async () => {
    mount()
    expect(await screen.findByRole('heading', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Plan ve kota' })).not.toBeInTheDocument()
    expect(api.getTenantSubscription).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('tab', { name: 'Abonelik' }))
    const plan = within(await screen.findByRole('region', { name: 'Plan ve kota' }))
    expect(await plan.findByText('Bu çalışma alanı için henüz bir plan atanmadı.')).toBeInTheDocument()
    expect(plan.getByRole('button', { name: 'Plan ata' })).toBeInTheDocument()
    expect(api.getTenantSubscription).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal))
    expect(storageApi.getPlatformTenantQuota).not.toHaveBeenCalled()
  })

  it('states the computers link and enrollment state once per page', async () => {
    mount('computers')
    await screen.findByRole('switch')
    expect(screen.getAllByRole('link', { name: 'Yedekleme bilgisayarlarını görüntüle' })).toHaveLength(1)
    expect(screen.getAllByText('Kayıt açık')).toHaveLength(1)
    expect(screen.queryByText('Yeni bilgisayar kaydı açık')).not.toBeInTheDocument()
  })


  it('shows counts, filtered links, memberships and recent tenant audit', async () => {
    mount()
    expect(await screen.findByRole('heading', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: "Yedekleme bilgisayarlarını görüntüle" })).toHaveAttribute('href', '/platform/agents?tenantId=tenant-a')
    expect(screen.getByRole('link', { name: "Tüm denetim kayıtları" })).toHaveAttribute('href', '/platform/audit?tenantId=tenant-a')
    expect(await screen.findByText('Üyelik rolü değiştirildi')).toBeInTheDocument()
    expect(screen.queryByText('Evet')).not.toBeInTheDocument()
    const auditRow = (screen.getByText('Üyelik rolü değiştirildi').closest('tr') as HTMLElement)
    await userEvent.click(within(auditRow).getByRole('button', { name: /İşlemler/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const panel = await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })
    expect(within(panel).getByText('Evet')).toBeInTheDocument()
    await userEvent.click(within(panel).getAllByRole('button', { name: 'Kapat' })[0]!)
    expect(api.getAudit).toHaveBeenCalledWith({ tenantId: 'tenant-a', page: 1, pageSize: 3 }, expect.any(AbortSignal))
    expect(api.getMemberships).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('tab', { name: 'Kişiler' }))
    expect(await screen.findByText('Ayşe Yılmaz')).toBeInTheDocument()
    expect(screen.getByText('Can Demir')).toBeInTheDocument()
    expect(screen.getByText('ayse')).toBeInTheDocument()
  })

  it('renames the tenant from a row that shows only the form while open', async () => {
    vi.mocked(api.renameTenant).mockResolvedValue({ tenantId: 'tenant-a', name: 'Acme Corp', memberCount: 2, agentCount: 4, enrollmentEnabled: true, planId: null, planName: null })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: actionName('Değiştir', 'Çalışma alanı adı') }))
    expect(screen.queryByText('Son denetim kayıtları')).not.toBeInTheDocument()
    const input = screen.getByLabelText(/^Ad/)
    await userEvent.clear(input)
    await userEvent.type(input, 'Acme Corp')
    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Vazgeç' }))
    expect(input).toHaveValue('Acme Corp')
    vi.mocked(api.getTenant).mockResolvedValue({ ...tenant, name: 'Acme Corp' })
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(api.renameTenant).toHaveBeenCalledWith('tenant-a', 'Acme Corp')
    expect(await screen.findByRole('heading', { name: 'Acme Corp' })).toBeInTheDocument()
    expect(await screen.findByText('Çalışma alanı adı güncellendi.')).toBeInTheDocument()
    expect(screen.getByText('Son denetim kayıtları')).toBeInTheDocument()
  })

  it('keeps an open rename form on a narrow screen without saving and drops it on another tab', async () => {
    const resize = resizableViewport()
    mount()
    await userEvent.click(await screen.findByRole('button', { name: actionName('Değiştir', 'Çalışma alanı adı') }))
    await userEvent.type(screen.getByLabelText(/^Ad/), ' 2')
    resize(1023)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeDisabled())
    expect(screen.getByLabelText(/^Ad/)).toHaveValue('Acme A.Ş. 2')
    expect(screen.getByText(/daha geniş bir ekran gerekir/)).toBeInTheDocument()
    resize(1440)
    await userEvent.click(screen.getByRole('tab', { name: 'Kişiler' }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Değişiklikleri at' }))
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.click(screen.getByRole('tab', { name: 'Özet' }))
    expect(await screen.findByRole('button', { name: actionName('Değiştir', 'Çalışma alanı adı') })).toBeInTheDocument()
    expect(screen.queryByLabelText(/^Ad/)).not.toBeInTheDocument()
    expect(api.renameTenant).not.toHaveBeenCalled()
  })

  it('keeps the open recovery key form on a narrow screen with nothing to send', async () => {
    vi.mocked(encryptionApi.getTenantEncryption).mockResolvedValue(makeTenantEncryption())
    const resize = resizableViewport()
    mount('security')
    await userEvent.click(await screen.findByRole('button', { name: actionName('Değiştir', 'Çalışma alanı kurtarma anahtarı') }))
    expect(screen.getByRole('heading', { name: 'Çalışma alanı kurtarma anahtarı' })).toHaveFocus()
    resize(1023)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' })).toBeDisabled())
    expect(screen.getByText(/daha geniş bir ekran gerekir/)).toBeInTheDocument()
    resize(1440)
  })

  it.each([[403, 'Bu alan yalnızca platform yöneticileri içindir.', false], [500, 'Veriler alınamadı', true]])('shows a %i on the keys as what it is', async (status, text, retry) => {
    vi.mocked(encryptionApi.getWrapKeys).mockRejectedValue(new ApiError(status))
    vi.mocked(encryptionApi.getTenantEncryption).mockResolvedValue(makeTenantEncryption())
    mount('security')
    expect(await screen.findByText(text)).toBeInTheDocument()
    expect(Boolean(screen.queryByRole('button', { name: 'Yeniden dene' }))).toBe(retry)
  })

  it('asks for confirmation before changing the enrollment policy', async () => {
    vi.mocked(api.setTenantEnrollment).mockResolvedValue({ tenantId: 'tenant-a', enabled: false, changed: true })
    mount('computers')
    await userEvent.click(await screen.findByRole('switch', { name: "Yeni yedekleme bilgisayarı kayıtlarına izin ver" }))
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent("Bilgisayar kaydı kapatılsın mı?")
    expect(api.setTenantEnrollment).not.toHaveBeenCalled()
    vi.mocked(api.getTenant).mockResolvedValue({ ...tenant, enrollment: { enabled: false, changedAt: '2026-10-07T09:00:00Z' } })
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydı kapat' }))
    expect(api.setTenantEnrollment).toHaveBeenCalledWith('tenant-a', false)
    await waitFor(() => expect(screen.getByRole('switch', { name: "Yeni yedekleme bilgisayarı kayıtlarına izin ver" })).toHaveAttribute('aria-checked', 'false'))
  })

  it('adds a member chosen from the searchable user list', async () => {
    vi.mocked(api.addMembership).mockResolvedValue({ userId: 'user-3', displayName: 'Deniz Kaya', loginIdentifier: 'deniz' })
    mount('people')
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Kullanıcı ara' }), 'den')
    await userEvent.click(screen.getByRole('button', { name: 'Ara' }))
    await waitFor(() => expect(api.getUsers).toHaveBeenLastCalledWith({ search: 'den', page: 1, pageSize: 20 }, expect.any(AbortSignal)))
    await userEvent.click(screen.getByRole('combobox', { name: 'Kullanıcı' }))
    expect(screen.queryByRole('option', { name: /Root/ })).not.toBeInTheDocument()
    await userEvent.click(await screen.findByRole('option', { name: 'Deniz Kaya (deniz)' }))
    await pickUser('Deniz Kaya (deniz)')
    vi.mocked(api.getMemberships).mockResolvedValue(paged([ayse, can, { userId: 'user-3', displayName: 'Deniz Kaya', loginIdentifier: 'deniz' }]))
    await userEvent.click(screen.getByRole('button', { name: 'Üye ekle' }))
    expect(api.addMembership).toHaveBeenCalledWith('tenant-a', 'user-3')
    expect(await screen.findByText('Deniz Kaya')).toBeInTheDocument()
  })

  it('does not offer stale users while a membership search is loading', async () => {
    const { promise, resolve } = Promise.withResolvers<PagedResult<PlatformUser>>()
    vi.mocked(api.getUsers).mockResolvedValueOnce(paged(users)).mockReturnValueOnce(promise)
    mount('people')
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Kullanıcı ara' }), 'other')
    await userEvent.click(screen.getByRole('button', { name: 'Ara' }))
    expect(screen.getByRole('combobox', { name: 'Kullanıcı' })).toBeDisabled()
    resolve(paged([]))
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Kullanıcı' })).toBeEnabled())
    await userEvent.click(screen.getByRole('combobox', { name: 'Kullanıcı' }))
    expect(screen.queryByRole('option', { name: 'Deniz Kaya (deniz)' })).not.toBeInTheDocument()
  })

  it('reports failure to load users for membership selection', async () => {
    vi.mocked(api.getUsers).mockRejectedValue(new ApiError(503))
    mount('people')
    expect(await screen.findByText('Sunucu isteği tamamlayamadı. Daha sonra tekrar deneyin.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Üye ekle' })).toBeDisabled()
  })

  it('reports an existing member (409) and a missing user (404) with safe messages', async () => {
    vi.mocked(api.addMembership).mockRejectedValueOnce(new ApiError(409, { error: 'already_member' })).mockRejectedValueOnce(new ApiError(404, { error: 'user_not_found' }))
    mount('people')
    await screen.findByText('Ayşe Yılmaz')
    await pickUser('Deniz Kaya (deniz)')
    await userEvent.click(screen.getByRole('button', { name: 'Üye ekle' }))
    expect(await screen.findByText("Bu kullanıcı zaten çalışma alanı üyesi.")).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Üye ekle' }))
    expect(await screen.findByText('Kullanıcı bulunamadı.')).toBeInTheDocument()
  })


  it('removes a member only after confirmation', async () => {
    vi.mocked(api.removeMembership).mockResolvedValue(undefined)
    mount('people')
    await screen.findByText('Can Demir')
    await userEvent.click(screen.getByRole('button', { name: actionName('İşlemler', 'Can Demir') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Kaldır' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(api.removeMembership).not.toHaveBeenCalled()
    vi.mocked(api.getMemberships).mockResolvedValue(paged([ayse]))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Üyeliği kaldır' }))
    expect(api.removeMembership).toHaveBeenCalledWith('tenant-a', 'user-2')
    await waitFor(() => expect(screen.queryByText('Can Demir')).not.toBeInTheDocument())
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  it('shows a not-found message for an unknown tenant', async () => {
    vi.mocked(api.getTenant).mockRejectedValue(new ApiError(404, { error: 'tenant_not_found' }))
    mount()
    expect(await screen.findByText('Kayıt bulunamadı')).toBeInTheDocument()
    expect(screen.getAllByRole('link').filter(link => link.getAttribute('href') === '/platform/tenants').length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: 'Yeniden dene' })).not.toBeInTheDocument()
  })

  it('paginates memberships through the members-page URL parameter', async () => {
    vi.mocked(api.getMemberships).mockResolvedValue(paged([ayse], { totalCount: 40 }))
    mount('people')
    await userEvent.click(await screen.findByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('?tab=people&members-page=2'))
    expect(api.getMemberships).toHaveBeenLastCalledWith('tenant-a', { page: 2, pageSize: 25 }, expect.any(AbortSignal))
  })

  it('lists the tenant\'s storage connections with permission-gated actions and adds a managed target for this tenant', async () => {
    const full = { canEdit: true, canSetQuotaScope: true, canToggle: true, canDelete: true, canManageSecret: true, canTest: true }
    vi.mocked(connectionApi.getPlatformTenantConnections).mockResolvedValue({ items: [
      makeManaged({ permissions: full }),
      makeConnection({ permissions: { ...noPermissions, canSetQuotaScope: true, canToggle: true } }),
    ] })
    vi.mocked(connectionApi.createPlatformConnection).mockResolvedValue(makeManaged())
    mount('storageConnections')
    expect(await screen.findByRole('heading', { name: 'Depolama bağlantıları' })).toBeInTheDocument()
    expect(connectionApi.getPlatformTenantConnections).toHaveBeenCalledWith('tenant-a', expect.any(AbortSignal))
    const managedHeading = (await screen.findAllByText('Merkezi depolama')).find(el => el.tagName === 'SPAN')!
    const managed = within(managedHeading.closest('tr') as HTMLElement)
    await userEvent.click(managed.getAllByRole('button', { name: /^İşlemler/ })[0]!)
    expect((await screen.findAllByRole('menuitem')).map((item) => item.textContent)).toEqual(['Düzenle', 'Platform kilidi koy', 'Test et', 'Sil', 'Teknik ayrıntılar'])
    await userEvent.keyboard('{Escape}')
    const localHeading = screen.getByText('Yerel disk')
    const local = within(localHeading.closest('tr') as HTMLElement)
    await userEvent.click(local.getAllByRole('button', { name: /^İşlemler/ })[0]!)
    expect((await screen.findAllByRole('menuitem')).map((item) => item.textContent)).toEqual(['Düzenle', 'Platform kilidi koy', 'Teknik ayrıntılar'])
    await userEvent.keyboard('{Escape}')
    expect(screen.queryByRole('columnheader', { name: "Çalışma alanı" })).not.toBeInTheDocument()

    await userEvent.click(screen.getByRole('button', { name: "Yönetilen hedef ekle" }))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('heading', { name: /(?:Managed target|Yönetilen hedef) ekle: Acme A.Ş./ })).toBeInTheDocument()
    expect(within(dialog).queryByLabelText("Çalışma alanı ara")).not.toBeInTheDocument()
    await userEvent.selectOptions(await within(dialog).findByLabelText("Depolama sağlayıcısı"), 'central')
    await userEvent.type(within(dialog).getByLabelText('Hedef adı'), 'İkinci hedef')
    await userEvent.click(within(dialog).getByRole('button', { name: "Yönetilen hedef ekle" }))
    await waitFor(() => expect(connectionApi.createPlatformConnection).toHaveBeenCalledWith('tenant-a', { providerType: 'central', name: 'İkinci hedef', ownership: 'PlatformManaged' }))

  })

  it('keeps one row menu and hides secondary connection columns at 1024 while the Columns menu can restore them', async () => {
    setViewportWidth(1024)
    vi.mocked(connectionApi.getPlatformTenantConnections).mockResolvedValue({ items: [makeManaged({ permissions: { canEdit: true, canSetQuotaScope: true, canToggle: true, canDelete: true, canManageSecret: true, canTest: true } })] })
    mount('storageConnections')

    const table = await screen.findByRole('table', { name: 'Depolama hedefleri' })
    expect(within(table).getByRole('columnheader', { name: 'Bağlantı' })).toBeInTheDocument()
    expect(within(table).queryByRole('columnheader', { name: 'Sahiplik' })).not.toBeInTheDocument()
    expect(await screen.findAllByRole('button', { name: /İşlemler/ })).toHaveLength(1)
    await userEvent.click(screen.getByRole('button', { name: 'Sütunlar' }))
    expect(await screen.findByRole('checkbox', { name: 'Sahiplik' })).not.toBeChecked()
  })

  it('shows the authorization state for the connections section on 403', async () => {
    vi.mocked(connectionApi.getPlatformTenantConnections).mockRejectedValue(new ApiError(403))
    mount('storageConnections')
    expect(await screen.findByRole('heading', { name: 'Depolama bağlantıları' })).toBeInTheDocument()
    expect(await screen.findByText('Bu alan için yetkiniz yok')).toBeInTheDocument()
  })

  it('renders storage connections without nested cards, quota StatusBadge with hyphen for null remaining, and no axe violations', async () => {
    vi.mocked(connectionApi.getPlatformTenantConnections).mockResolvedValue({ items: [makeManaged()] })
    vi.mocked(storageApi.getPlatformTenantQuota).mockResolvedValue({
      tenantId: 'tenant-a',
      limitBytes: null,
      unlimited: true,
      usedBytes: 0,
      reservedBytes: 0,
      remainingBytes: null,
      state: 'Unlimited',
      warningThreshold: 80,
      criticalThreshold: 95,
      accountingMode: 'LogicalArtifactBytes',
      enforcementMode: 'BlockNewBackups',
      subscriptionStatus: 'NoSubscription',
      newBackupsAllowed: false,
      denialCode: 'subscription_required',
      plan: null,
      includedStorageScopes: [{ kind: 'all' }],
      calculatedAt: '2026-10-08T12:00:00Z',
      policy: { policyId: 'policy-1', key: 'default', version: 1 },
    })
    const { container } = mount('storageConnections')
    const connectionsSection = await screen.findByRole('region', { name: 'Depolama bağlantıları' })
    await within(connectionsSection).findAllByText('Merkezi depolama')
    expect(connectionsSection).not.toHaveClass('bg-card')
    expect(container.querySelectorAll('.text-card-foreground .text-card-foreground')).toHaveLength(0)
    await userEvent.click(screen.getByRole('tab', { name: 'Depolama' }))
    const storageSection = await screen.findByRole('region', { name: /Depolama ve Kota/ })
    await within(storageSection).findByText('Geçerli limit')
    expect(within(storageSection).getByText('Abonelik yok')).toBeInTheDocument()
    expect(within(storageSection).getByText('Abonelik yok').closest('[data-variant]')).toHaveAttribute('data-variant', 'neutral')
    expect(within(storageSection).queryByText('Kalan')).not.toBeInTheDocument()
    expect(within(storageSection).queryByRole('meter')).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('shows stopped deletions with a restart button and agent note on the storage tab of an active workspace', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: null, deleted: 0, waiting: 0, stopped: 3, retryable: 2, unverified: 0 })
    const { container } = mount('storage')
    expect(await screen.findByText('Duran silmeler: 3')).toBeVisible()
    const restart = screen.getByRole('button', { name: 'Silmeyi yeniden başlat' })
    expect(screen.getByText('1 kopya yedekleme bilgisayarı tarafından silinir; buradan yeniden başlatılamaz.')).toBeVisible()
    expect(await axeViolations(container)).toEqual([])
    await userEvent.click(restart)
    await waitFor(() => expect(api.retryStoppedTenantDeletion).toHaveBeenCalledWith('tenant-a'))
  })

  it('does not offer workspace deletion when the deletion status cannot be read', async () => {
    vi.mocked(api.getTenantDeletion).mockRejectedValue(new ApiError(500))
    const { client } = mount()
    client.setDefaultOptions({ queries: { retryOnMount: false } })
    expect(await screen.findByRole('heading', { name: 'Acme A.Ş.' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Çalışma alanını sil' })).not.toBeInTheDocument()
  })
})

function makeArea(id: string, name: string, overrides: Partial<StorageArea> = {}): StorageArea {
  return {
    id, name, rootDirectory: `/srv/${id}`, volumeIdentity: `volume-${id}`, reservedFreeBytes: 0, enabled: true,
    mountCheckRequired: false, mountSource: null, createdAt: '2026-10-01T09:00:00Z', updatedAt: '2026-10-01T09:00:00Z',
    workspaceCount: 0, serving: true, lastCheckedAt: '2026-10-01T09:00:00Z',
    capacity: { totalBytes: 1000, usedBytes: 100, freeBytes: 900, allocatableBytes: 800, status: 'ok', available: true, unavailableReason: null, diagnostic: null },
    ...overrides,
  }
}

function makeMove(overrides: Partial<WorkspaceMove> = {}): WorkspaceMove {
  return {
    id: 'move-1', workspaceId: 'tenant-a', sourceAreaId: 'area-source', targetAreaId: 'area-target',
    state: 'copying', phase: 'copy', cleanupState: 'none', totalBytes: 2048, copiedBytes: 1024, verifiedBytes: 512, reservedBytes: 2048,
    attemptCount: 1, lastError: null, createdAt: '2026-10-01T09:00:00Z', updatedAt: '2026-10-01T09:01:00Z',
    publishedAt: null, committedAt: null, completedAt: null, ...overrides,
  }
}

describe('workspace storage move', () => {
  beforeEach(() => {
    const source = makeArea('area-source', 'Kaynak Alan', { workspaceCount: 1 })
    const target = makeArea('area-target', 'Hedef Alan')
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [source, target] })
    vi.mocked(storageApi.getAreaWorkspaces).mockImplementation(async (areaId) => ({ items: areaId === source.id ? [{ id: 'tenant-a', name: 'Acme A.Ş.' }] : [] }))
  })

  async function startMove() {
    await userEvent.click(await screen.findByRole('button', { name: 'Taşı' }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(within(dialog).getByRole('combobox', { name: 'Hedef depolama alanı' }))
    await userEvent.click(await screen.findByRole('option', { name: /Hedef Alan/ }))
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Bu çalışma alanı için bakım penceresini onaylıyorum.' }))
    return dialog
  }

  it('shows the assigned area, requires maintenance confirmation and renders the polled progress', async () => {
    setViewport(true)
    vi.mocked(storageApi.requestWorkspaceMove).mockResolvedValue({ moveId: 'move-1', state: 'pending' })
    vi.mocked(storageApi.getWorkspaceMove).mockResolvedValue(makeMove())
    const { container } = mount('storage')

    expect(await screen.findByText('Kaynak Alan')).toBeInTheDocument()
    const dialog = await startMove()
    expect(within(dialog).getByRole('button', { name: 'Taşımayı başlat' })).toBeEnabled()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Taşımayı başlat' }))

    await waitFor(() => expect(storageApi.requestWorkspaceMove).toHaveBeenCalledWith({ workspaceId: 'tenant-a', targetAreaId: 'area-target', maintenanceConfirmed: true }))
    expect(await within(dialog).findByText('Kopyalanan')).toBeInTheDocument()
    expect(within(dialog).getByText('Kopyalanıyor')).toBeInTheDocument()
    expect(within(dialog).getByText(/512 B/)).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kapat' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Ayrıntıları aç' }))
    expect(await screen.findByRole('dialog')).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('refreshes the binding shown once the move completes', async () => {
    setViewport(true)
    vi.mocked(storageApi.requestWorkspaceMove).mockResolvedValue({ moveId: 'move-1', state: 'pending' })
    vi.mocked(storageApi.getWorkspaceMove).mockResolvedValue(makeMove({ state: 'completed', cleanupState: 'done' }))
    mount('storage')

    await screen.findByText('Kaynak Alan')
    const dialog = await startMove()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Taşımayı başlat' }))

    expect(await within(dialog).findByText('Taşıma tamamlandı; çalışma alanı yeni depolama alanına bağlandı.')).toBeInTheDocument()
    await waitFor(() => expect(storageApi.getStorageAreas).toHaveBeenCalledTimes(2))
  })

  it.each([
    ['workspace_busy', 'Çalışma alanında süren bir yedekleme, geri yükleme veya açık bir yükleme oturumu var. İşlemler bitince yeniden deneyin.'],
    ['mount_access_active', 'Çalışma alanına doğrudan disk erişimi açık. Erişimi kapatıp yeniden deneyin.'],
    ['insufficient_space', 'Depolamada yeterli boş alan yok.'],
  ])('shows the %s refusal as its own text', async (code, message) => {
    setViewport(true)
    vi.mocked(storageApi.requestWorkspaceMove).mockRejectedValue(new ApiError(409, { error: code }))
    mount('storage')

    await screen.findByText('Kaynak Alan')
    const dialog = await startMove()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Taşımayı başlat' }))

    expect(await within(dialog).findByText((content) => content.includes(message))).toBeInTheDocument()
  })

  it('shows a cleanup failure and retries it through the move endpoint', async () => {
    setViewport(true)
    vi.mocked(storageApi.requestWorkspaceMove).mockResolvedValue({ moveId: 'move-1', state: 'pending' })
    vi.mocked(storageApi.getWorkspaceMove).mockResolvedValue(makeMove({ state: 'cleaning', cleanupState: 'failed' }))
    vi.mocked(storageApi.retryWorkspaceMoveCleanup).mockResolvedValue({ outcome: 'retried' })
    mount('storage')

    await screen.findByText('Kaynak Alan')
    const dialog = await startMove()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Taşımayı başlat' }))

    expect(await within(dialog).findByText((content) => content.includes('Kaynak klasör temizlenemedi.'))).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Temizliği yeniden dene' }))
    await waitFor(() => expect(storageApi.retryWorkspaceMoveCleanup).toHaveBeenCalledWith('move-1'))
  })

  it('offers no move control on small screens', async () => {
    setViewport(false)
    mount('storage')

    expect(await screen.findByText('Kaynak Alan')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Taşı' })).not.toBeInTheDocument()
  })
})

describe('PlatformTenantDetailPage below the desktop breakpoint', () => {
  it.each([
    ['subscription', 'Plan ata'],
    ['storage', 'Kullanımı doğrula'],
    ['storage', 'Baştan hesapla'],
    ['storageConnections', 'Yönetilen hedef ekle'],
    ['security', 'Anahtarı döndür'],
  ])('hides %s mutation %s on mobile and shows it on desktop', async (tab, name) => {
    setViewport(false)
    const mobile = mount(tab)
    await screen.findByRole('tabpanel')
    await waitFor(() => expect(screen.queryByText(/yükleniyor/i)).not.toBeInTheDocument())
    expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
    mobile.unmount()
    setViewport(true)
    mount(tab)
    expect(await screen.findByRole('button', { name })).toBeInTheDocument()
  })
})

it('shows the workspace hierarchy with the workspace as the current crumb', async () => {
  mount()
  await screen.findByRole('heading', { name: 'Acme A.Ş.' })
  const nav = screen.getByRole('navigation', { name: 'Sayfa yolu' })
  expect(within(nav).getByRole('link', { name: 'Platform' })).toHaveAttribute('href', '/platform')
  expect(within(nav).getByRole('link', { name: 'Çalışma alanları' })).toHaveAttribute('href', '/platform/tenants')
  expect(within(nav).getByText('Acme A.Ş.')).toHaveAttribute('aria-current', 'page')
})
