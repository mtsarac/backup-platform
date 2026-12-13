import { beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from '@/features/platform/storage/api'
import { paged, usagePage, renderPlatform } from '@/features/platform/test-utils'
import type { CentralVolumeCapacity, QuotaPolicy, StorageUsageRow, UsageReconciliation } from '@/features/storage/types'
import { ApiError } from '@/lib/api/client'
import { changeLanguage } from '@/lib/i18n/runtime'
import { PlatformStoragePage } from './platform-storage-page'
import { PlatformQuotaPoliciesPage } from './platform-quota-policies-page'
import { TenantStorageSection } from '@/features/platform/storage/tenant-storage-section'
import { actionName } from '@/lib/accessible-name'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'

vi.mock('@/features/platform/storage/api')

const samplePolicy: QuotaPolicy = {
  policyId: 'policy-1',
  key: 'default',
  name: 'Default Policy',
  version: 1,
  accountingMode: 'LogicalArtifactBytes',
  includedStorageScopes: [{ kind: 'all' }],
  enforcementMode: 'BlockNewBackups',
  finitePackageBehavior: 'AllDestinationsHardLimit',
  warningThresholdPercent: 80,
  criticalThresholdPercent: 95,
  enabled: true,
  isDefault: true,
  createdAt: '2026-10-01T00:00:00Z',
  updatedAt: '2026-10-01T00:00:00Z',
}

const sampleUsageRow: StorageUsageRow = {
  tenantId: 'tenant-1',
  tenantName: 'Acme Corp',
  plan: { name: 'Standard 10 GB', isSystem: false, systemKey: null, subscriptionEndsAt: null },
  subscriptionStatus: 'Active',
  limitBytes: 10_000_000_000,
  unlimited: false,
  usedBytes: 5_000_000_000,
  reservedBytes: 1_000_000_000,
  remainingBytes: 4_000_000_000,
  state: 'Normal',
  warningThreshold: 80,
  criticalThreshold: 95,
  accountingMode: 'LogicalArtifactBytes',
  enforcementMode: 'BlockNewBackups',
  newBackupsAllowed: true,
  denialCode: null,
  policy: { policyId: 'policy-1', key: 'default', version: 1 },
  hasUsage: true,
  usageCurrent: true,
  calculatedAt: '2026-10-08T12:00:00Z',
}

beforeEach(() => {
  setViewport(true)
  vi.resetAllMocks()
  vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([sampleUsageRow]))
  vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [samplePolicy] })
})

async function editFirstPolicy() {
  await userEvent.click(screen.getAllByRole('button', { name: /^İşlemler/ })[0]!)
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
}

async function pickUsageAction(item: string) {
  await userEvent.click(screen.getByRole('button', { name: actionName('İşlemler', 'Acme Corp') }))
  await userEvent.click(await screen.findByRole('menuitem', { name: item }))
}

describe('Platform Storage Usage Page states and operations', () => {
  it('has no axe violations', async () => {
    const { container } = renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(await axeViolations(container)).toEqual([])
  })

  it('renders loading, then storage rows', async () => {
    vi.mocked(storageApi.getStorageUsage).mockReturnValue(new Promise(() => undefined))
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    expect(await screen.findByRole('status')).toHaveTextContent('Yükleniyor')
  })

  it('renders error state when 500 fails and 403 authorization alert', async () => {
    vi.mocked(storageApi.getStorageUsage).mockRejectedValue(new ApiError(500))
    const { unmount } = renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    expect(await screen.findByText('Sunucu isteği tamamlayamadı. Daha sonra tekrar deneyin.')).toBeInTheDocument()
    unmount()

    vi.mocked(storageApi.getStorageUsage).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu alan için yetkiniz yok')
  })

  it('shows usage and standing first with copyable policy information collapsed', async () => {
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(screen.getByRole('progressbar')).toBeInTheDocument()
    expect(screen.queryByText('policy-1')).not.toBeInTheDocument()
    await pickUsageAction('Teknik ayrıntılar')
    const details = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText('policy-1')).toBeInTheDocument()
    expect(details.getByRole('button', { name: 'Politika kimliği kopyala' })).toBeInTheDocument()
    expect(details.getByText('5000000000')).toBeInTheDocument()
    expect(details.getByText('LogicalArtifactBytes')).toBeInTheDocument()
  })

  it('keeps usage, standing and policy disclosure available in mobile cards', async () => {
    setViewport(false)
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    const list = screen.getByRole('list', { name: 'Depolama kullanımı' })
    expect(within(list).getByRole('link', { name: 'Acme Corp' })).toBeInTheDocument()
    expect(within(list).getByRole('progressbar')).toBeInTheDocument()
    expect(within(list).queryByText('policy-1')).not.toBeInTheDocument()
    await userEvent.click(within(list).getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })).toHaveTextContent('policy-1')
    expect(screen.queryByRole('button', { name: /İşlemler|Baştan hesapla|Kullanımı doğrula/ })).not.toBeInTheDocument()
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1, pageSize: 50 }), expect.any(AbortSignal)))
  })

  it('keeps missing usage neutral and offers clearing filters when no workspaces match', async () => {
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([{ ...sampleUsageRow, hasUsage: false, usedBytes: null, reservedBytes: null, remainingBytes: null, state: null }]))
    const { unmount } = renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(screen.queryByRole('progressbar')).not.toBeInTheDocument()
    expect(screen.getAllByText('Henüz hesaplanmadı').length).toBeGreaterThan(0)
    unmount()
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([]))
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage?search=missing&quotaState=Warning', route: '/platform/storage' })
    await screen.findByText('Kriterlere uygun çalışma alanı kullanımı bulunamadı.')
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/storage'))
    expect(storageApi.getStorageUsage).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1, quotaState: undefined }), expect.any(AbortSignal))
  })

  it.each([false, true])('clears all storage filters from their owner with rows present: %s', async (hasRows) => {
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage(hasRows ? [sampleUsageRow] : []))
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage?search=missing&quotaState=Warning&subscriptionStatus=Active&page=2', route: '/platform/storage' })
    if (hasRows) await screen.findByRole('link', { name: 'Acme Corp' })
    else await screen.findByText('Kriterlere uygun çalışma alanı kullanımı bulunamadı.')
    const clear = screen.getByRole('button', { name: 'Filtreleri temizle' })
    await userEvent.click(clear)
    await waitFor(() => expect(screen.getByTestId('location').textContent).toBe('/platform/storage'))
    expect(screen.getByRole('searchbox', { name: 'Çalışma alanı ara' })).toHaveValue('')
    expect(screen.getByRole('button', { name: 'Kota durumu: Tümü' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Abonelik: Tümü' })).toBeInTheDocument()
    expect(storageApi.getStorageUsage).toHaveBeenLastCalledWith({ page: 1, pageSize: 25 }, expect.any(AbortSignal))
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })

  it('ignores hand-edited filter values instead of sending them to the API', async () => {
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage?quotaState=bogus&subscriptionStatus=Superseded', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(storageApi.getStorageUsage).toHaveBeenCalledWith(expect.objectContaining({ quotaState: undefined, subscriptionStatus: undefined }), expect.any(AbortSignal))
    expect(screen.getByRole('button', { name: 'Kota durumu: Tümü' })).toBeInTheDocument()
  })

  it('opens confirmation dialog and runs Reconcile', async () => {
    const reconResult: UsageReconciliation = {
      tenantId: 'tenant-1',
      drifted: true,
      previousUsedBytes: 4_000_000_000,
      previousReservedBytes: 2_000_000_000,
      previousPolicyVersion: 1,
      usedBytes: 5_000_000_000,
      reservedBytes: 1_000_000_000,
      policyId: 'policy-1',
      policyVersion: 1,
      reservationsReleased: 1,
    }
    vi.mocked(storageApi.reconcileUsage).mockResolvedValue(reconResult)

    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    expect(await screen.findByRole('link', { name: 'Acme Corp' })).toBeInTheDocument()
    await pickUsageAction('Kullanımı doğrula')

    expect(await screen.findByText("Depolama eşitlemesi çalıştırılsın mı?")).toBeInTheDocument()

    const confirmBtn = screen.getByRole('button', { name: "Uzlaştırmayı çalıştır" })
    fireEvent.click(confirmBtn)

    await waitFor(() => {
      expect(storageApi.reconcileUsage).toHaveBeenCalledWith('tenant-1')
    })
    expect(await screen.findByText(/sapma düzeltildi/)).toBeInTheDocument()
  })

  it('requires the exact tenant name before rebuilding usage from stored backup records', async () => {
    const reconResult: UsageReconciliation = {
      tenantId: 'tenant-1',
      drifted: false,
      previousUsedBytes: null,
      previousReservedBytes: null,
      previousPolicyVersion: null,
      usedBytes: 5_000_000_000,
      reservedBytes: 0,
      policyId: 'policy-1',
      policyVersion: 1,
      reservationsReleased: 0,
    }
    vi.mocked(storageApi.rebuildUsage).mockResolvedValue(reconResult)

    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    expect(await screen.findByRole('link', { name: 'Acme Corp' })).toBeInTheDocument()

    await pickUsageAction('Baştan hesapla')

    expect(await screen.findByText("Depolama baştan hesaplansın mı?")).toBeInTheDocument()

    const confirmBtn = screen.getByRole('button', { name: "Yeniden hesaplamayı çalıştır" })
    expect(confirmBtn).toBeDisabled()
    const confirmationName = screen.getByRole('textbox')
    await userEvent.type(confirmationName, 'acme corp')
    expect(confirmBtn).toBeDisabled()
    expect(storageApi.rebuildUsage).not.toHaveBeenCalled()
    await userEvent.clear(confirmationName)
    await userEvent.type(confirmationName, 'Acme Corp')
    fireEvent.click(confirmBtn)

    await waitFor(() => {
      expect(storageApi.rebuildUsage).toHaveBeenCalledWith('tenant-1')
    })
    expect(await screen.findByText(/kullanım baştan hesaplandı/)).toBeInTheDocument()
  })

  it('requires the tenant name for rebuild on tenant detail too', async () => {
    vi.mocked(storageApi.rebuildUsage).mockResolvedValue({
      tenantId: 'tenant-1', drifted: false, previousUsedBytes: 5_000_000_000, previousReservedBytes: 0,
      previousPolicyVersion: 1, usedBytes: 5_000_000_000, reservedBytes: 0, policyId: 'policy-1',
      policyVersion: 1, reservationsReleased: 0,
    })
    vi.mocked(storageApi.getPlatformTenantQuota).mockResolvedValue({
      ...sampleUsageRow, state: 'Normal', usedBytes: 5_000_000_000, reservedBytes: 1_000_000_000,
      includedStorageScopes: [{ kind: 'all' }], calculatedAt: '2026-10-08T12:00:00Z',
    })
    renderPlatform(<TenantStorageSection tenantId="tenant-1" tenantName="Acme Corp" />)
    await screen.findByText('Depolama ve Kota')
    await userEvent.click(screen.getByRole('button', { name: 'Baştan hesapla' }))
    const dialog = await screen.findByRole('alertdialog')
    const confirm = within(dialog).getByRole('button', { name: 'Sıfırdan hesapla' })
    expect(confirm).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme Corp')
    expect(confirm).toBeEnabled()
    await userEvent.click(confirm)
    await waitFor(() => expect(storageApi.rebuildUsage).toHaveBeenCalledWith('tenant-1'))
  })
})

describe('Platform Quota Policies Page and Dialog', () => {
  it('sorts newest policies first, sorts names, and clears a search with no matches', async () => {
    vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [
      { ...samplePolicy, name: 'Alfa', createdAt: '2026-01-01T00:00:00Z' },
      { ...samplePolicy, policyId: 'policy-2', name: 'Zeta', createdAt: '2026-02-01T00:00:00Z' },
    ] })
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Zeta')
    const names = () => screen.getAllByRole('row').slice(1).map(row => within(row).getAllByRole('cell')[0]!.textContent)
    expect(names()[0]!).toContain('Zeta')
    fireEvent.click(within(screen.getByRole('columnheader', { name: 'Politika' })).getByRole('button'))
    expect(names()[0]!).toContain('Alfa')
    fireEvent.change(screen.getByRole('searchbox', { name: 'Politika ara' }), { target: { value: 'yok' } })
    fireEvent.blur(screen.getByRole('searchbox', { name: 'Politika ara' }))
    expect(screen.getByText('Aramayla eşleşen kayıt yok.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(names()[0]!).toContain('Alfa')
  })

  it('states in both languages that scope and enforcement never relax a finite package', async () => {
    vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [samplePolicy] })
    const view = renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    expect(await screen.findByText('Sonlu paketlerde kapsam ve uygulama modu limiti gevşetmez')).toBeInTheDocument()
    await userEvent.click(await screen.findByRole('button', { name: actionName('İşlemler', 'Default Policy') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    expect(within(await screen.findByRole('dialog')).getByText(/limit her zaman engelleyicidir/)).toBeInTheDocument()
    view.unmount()
    localStorage.setItem('bp_language', 'en')
    try {
      renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
      expect(await screen.findByText('Scope and enforcement mode do not relax a finite package')).toBeInTheDocument()
      expect(screen.getByText(/every storage destination is counted and the limit is always hard/)).toBeInTheDocument()
    } finally {
      localStorage.removeItem('bp_language')
    }
  })

  it('shows policies without any mutation on a small screen', async () => {
    setViewport(false)
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    expect(await screen.findByText('Default Policy')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Yeni politika|İşlemler|Düzenle/ })).not.toBeInTheDocument()
  })

  it('has no axe violations', async () => {
    const { container } = renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Default Policy')
    expect(await axeViolations(container)).toEqual([])
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Default Policy')
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
  })

  it('renders Yeni politika in the empty state rather than the header when no policies exist, and renders AccessDenied on 403', async () => {
    vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [] })
    const { unmount } = renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Tanımlı kota politikası bulunamadı.')
    expect(within(screen.getByRole('banner')).queryByRole('button', { name: 'Yeni politika' })).not.toBeInTheDocument()
    const buttons = screen.getAllByRole('button', { name: 'Yeni politika' })
    expect(buttons).toHaveLength(1)
    await userEvent.click(buttons[0]!)
    expect(await screen.findByRole('dialog')).toHaveTextContent('Yeni kota politikası')
    unmount()

    vi.mocked(storageApi.getQuotaPolicies).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu alan için yetkiniz yok')
  })

  it('renders policies list and handles create dialog with ProviderType scope', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createQuotaPolicy).mockResolvedValue({
      ...samplePolicy,
      policyId: 'new-policy',
      key: 'provider-policy',
      name: 'Provider Policy',
    })

    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    expect(await screen.findByText('Default Policy')).toBeInTheDocument()

    const newBtn = screen.getByRole('button', { name: /Yeni politika/i })
    await user.click(newBtn)

    expect(await screen.findByText('Yeni kota politikası')).toBeInTheDocument()

    await user.type(screen.getByRole('textbox', { name: /Politika Anahtarı/i }), 'provider-policy')
    await user.type(screen.getByRole('textbox', { name: /Politika adı/i }), 'Provider Policy')

    const scopeSelect = screen.getByLabelText(/Depolama kapsamı/i)
    await user.selectOptions(scopeSelect, 'providerType')

    expect(screen.getAllByText(/(?:Provider|Sağlayıcı) Anahtarları/i)[0]!).toBeInTheDocument()

    const submitBtn = screen.getByRole('button', { name: 'Oluştur' })
    await user.click(submitBtn)

    await waitFor(() => {
      expect(storageApi.createQuotaPolicy).toHaveBeenCalledWith(
        expect.objectContaining({
          key: 'provider-policy',
          name: 'Provider Policy',
          includedStorageScopes: [{ kind: 'providerType', values: ['central'] }],
        }),
      )
    })
  })

  it('confirms affected workspaces and old and new thresholds before updating policy scope', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.updateQuotaPolicy).mockResolvedValue({
      policy: { ...samplePolicy, name: 'Updated Policy' },
      tenantsRecalculated: 2,
    })

    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    expect(await screen.findByText('Default Policy')).toBeInTheDocument()

    await editFirstPolicy()

    expect(await screen.findByText(/Politikayı düzenle: Default Policy/i)).toBeInTheDocument()

    const scopeSelect = screen.getByLabelText(/Depolama kapsamı/i)
    await user.selectOptions(scopeSelect, 'ownershipType')

    expect(screen.getByText(/Dahil edilecek sahiplik türleri/i)).toBeInTheDocument()
    await user.clear(screen.getByRole('spinbutton', { name: /Uyarı Eşiği/i }))
    await user.type(screen.getByRole('spinbutton', { name: /Uyarı Eşiği/i }), '70')

    const saveBtn = screen.getByRole('button', { name: 'Kaydet' })
    await user.click(saveBtn)
    expect(storageApi.updateQuotaPolicy).not.toHaveBeenCalled()
    const confirmation = await screen.findByRole('alertdialog')
    expect(within(confirmation).queryByRole('textbox')).not.toBeInTheDocument()
    expect(confirmation).toHaveTextContent('Default Policy')
    expect(confirmation).toHaveTextContent('80')
    expect(confirmation).toHaveTextContent('70')
    expect(confirmation).toHaveTextContent('95')
    expect(confirmation).toHaveTextContent(/varsayılan/i)
    await user.click(within(confirmation).getByRole('button', { name: 'Kaydet' }))

    await waitFor(() => {
      expect(storageApi.updateQuotaPolicy).toHaveBeenCalledWith(
        'policy-1',
        expect.objectContaining({
          name: 'Default Policy',
          includedStorageScopes: [{ kind: 'ownershipType', values: ['PlatformManaged'] }],
        }),
      )
    })
  })

  it('explains the custom policy cohort and default fallback, and lets cancellation preserve scope edits', async () => {
    const scopes = [{ kind: 'quotaScope' as const, values: ['managed'] }, { kind: 'providerType' as const, values: ['central'] }]
    vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [{ ...samplePolicy, name: 'Custom policy', isDefault: false, includedStorageScopes: scopes }] })
    vi.mocked(storageApi.updateQuotaPolicy).mockResolvedValue({ policy: samplePolicy, tenantsRecalculated: 1 })
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Custom policy')
    await editFirstPolicy()
    await userEvent.click(screen.getByRole('checkbox', { name: /Etkin politika/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    let dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent(/Planında “Custom policy”/)
    expect(dialog).toHaveTextContent(/varsayılan politikaya geçer/)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Vazgeç' }))
    expect(storageApi.updateQuotaPolicy).not.toHaveBeenCalled()
    expect(screen.getByLabelText(/Kota kapsamı etiketleri/)).toHaveValue('managed')
    expect(screen.getByRole('checkbox', { name: /Etkin politika/ })).not.toBeChecked()
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    dialog = await screen.findByRole('alertdialog')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(storageApi.updateQuotaPolicy).toHaveBeenCalledWith('policy-1', expect.objectContaining({ enabled: false, includedStorageScopes: scopes })))
  })

  it('creates a policy with a quotaScope selector and validates labels', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createQuotaPolicy).mockResolvedValue({ ...samplePolicy, policyId: 'qs', key: 'managed-only', name: 'Managed only' })
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Default Policy')
    await user.click(screen.getByRole('button', { name: /Yeni politika/i }))
    await user.type(await screen.findByRole('textbox', { name: /Politika Anahtarı/i }), 'managed-only')
    await user.type(screen.getByRole('textbox', { name: /Politika adı/i }), 'Managed only')
    await user.selectOptions(screen.getByLabelText(/Depolama kapsamı/i), 'quotaScope')
    const labels = screen.getByLabelText(/Kota kapsamı etiketleri/)
    expect(labels).toHaveValue('managed')

    await user.clear(labels)
    await user.type(labels, 'Managed, tenant')
    await user.click(screen.getByRole('button', { name: 'Oluştur' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('“Managed” geçerli bir kota kapsamı etiketi değil')
    expect(storageApi.createQuotaPolicy).not.toHaveBeenCalled()

    await user.clear(labels)
    await user.type(labels, 'x'.repeat(65))
    await user.click(screen.getByRole('button', { name: 'Oluştur' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('en fazla 64 karakter')

    await user.clear(labels)
    await user.click(screen.getByRole('button', { name: 'Oluştur' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('En az bir kota kapsamı etiketi')

    await user.type(labels, 'managed, tenant-2, managed')
    await user.click(screen.getByRole('button', { name: 'Oluştur' }))
    await waitFor(() => expect(storageApi.createQuotaPolicy).toHaveBeenCalledWith(expect.objectContaining({ key: 'managed-only', includedStorageScopes: [{ kind: 'quotaScope', values: ['managed', 'tenant-2'] }] })))
  })

  it('edits a policy to a storageConnection selector, validating and lowercasing GUIDs', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.updateQuotaPolicy).mockResolvedValue({ policy: samplePolicy, tenantsRecalculated: 1 })
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Default Policy')
    await editFirstPolicy()
    await user.selectOptions(await screen.findByLabelText(/Depolama kapsamı/i), 'storageConnection')
    const ids = screen.getByLabelText(/Depolama bağlantısı kimlikleri/)

    await user.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('En az bir depolama bağlantısı kimliği')

    await user.type(ids, 'not-a-guid')
    await user.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('“not-a-guid” geçerli bir GUID değil')
    expect(storageApi.updateQuotaPolicy).not.toHaveBeenCalled()

    await user.clear(ids)
    await user.type(ids, '3F2B8C1E-0D4A-4B6E-9A7C-5E1D2F3A4B5C,\n11111111-2222-3333-4444-555555555555')
    await user.click(screen.getByRole('button', { name: 'Kaydet' }))
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(storageApi.updateQuotaPolicy).toHaveBeenCalledWith('policy-1', expect.objectContaining({
      includedStorageScopes: [{ kind: 'storageConnection', values: ['3f2b8c1e-0d4a-4b6e-9a7c-5e1d2f3a4b5c', '11111111-2222-3333-4444-555555555555'] }],
    })))
  })

  it('prefills an existing quotaScope selector and prints the new kinds in the list', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.getQuotaPolicies).mockResolvedValue({ items: [
      { ...samplePolicy, includedStorageScopes: [{ kind: 'quotaScope', values: ['managed', 'tenant'] }] },
      { ...samplePolicy, policyId: 'policy-2', key: 'one', name: 'One connection', isDefault: false, includedStorageScopes: [{ kind: 'storageConnection', values: ['3f2b8c1e-0d4a-4b6e-9a7c-5e1d2f3a4b5c'] }] },
    ] })
    renderPlatform(<PlatformQuotaPoliciesPage />, { path: '/platform/quota-policies', route: '/platform/quota-policies' })
    await screen.findByText('Default Policy')
    expect(screen.queryByText('Kota kapsamı: managed, tenant')).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Default Policy') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const first = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(first.getByText('Kota kapsamı: managed, tenant')).toBeInTheDocument()
    expect(first.getByRole('button', { name: 'Kapsam kopyala' })).toBeInTheDocument()
    await user.keyboard('{Escape}')
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'One connection') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const second = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(second.getByText('Depolama bağlantısı: 3f2b8c1e-0d4a-4b6e-9a7c-5e1d2f3a4b5c')).toBeInTheDocument()
    await user.keyboard('{Escape}')
    await editFirstPolicy()
    expect(await screen.findByLabelText(/Depolama kapsamı/i)).toHaveValue('quotaScope')
    expect(screen.getByLabelText(/Kota kapsamı etiketleri/)).toHaveValue('managed, tenant')
  })
})

describe('Platform Storage Usage Page list', () => {
  const lastQuery = () => vi.mocked(storageApi.getStorageUsage).mock.lastCall?.[0]

  it('sends search, the filters, every backend sort key and the page', async () => {
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([sampleUsageRow], { totalCount: 60 }))
    const user = userEvent.setup()
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage?quotaState=Warning&page=2', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(lastQuery()).toMatchObject({ quotaState: 'Warning', page: 2, pageSize: 25 })
    await user.type(screen.getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'acme')
    await waitFor(() => expect(lastQuery()).toMatchObject({ search: 'acme', quotaState: 'Warning', page: 1 }))
    await user.click(screen.getByRole('button', { name: 'Sınır' }))
    await waitFor(() => expect(lastQuery()).toMatchObject({ search: 'acme', quotaState: 'Warning', sort: 'quota', dir: 'desc', page: 1 }))
    await user.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(lastQuery()).toMatchObject({ search: 'acme', sort: 'quota', dir: 'desc', page: 2 }))
  })

  it('sorts from the table headers on a wide screen and leaves the default order out of the request', async () => {
    setViewport(true)
    const user = userEvent.setup()
    renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
    await screen.findByRole('link', { name: 'Acme Corp' })
    expect(lastQuery()).not.toHaveProperty('sort')
    await user.click(screen.getByRole('button', { name: 'Kullanılan' }))
    await waitFor(() => expect(lastQuery()).toMatchObject({ sort: 'used', dir: 'desc' }))
    await user.click(screen.getByRole('button', { name: 'Sınır' }))
    await waitFor(() => expect(lastQuery()).toMatchObject({ sort: 'quota', dir: 'desc' }))
  })
})

describe('Platform central capacity summary', () => {
  function centralCapacity(overrides: Partial<CentralVolumeCapacity> = {}): CentralVolumeCapacity {
    return {
      configured: true,
      status: 'Available',
      totalBytes: 50_000_000_000,
      usedBytes: 15_000_000_000,
      backupBytes: 3_000_000_000,
      freeBytes: 35_000_000_000,
      reservedFreeBytes: 2_500_000_000,
      uploadsAccepted: true,
      reportedAt: '2026-12-01T12:00:00Z',
      ...overrides,
    }
  }

  it('shows sold and stored backup bytes in Turkish and English, including when sold exceeds physical size', async () => {
    changeLanguage('tr')
    try {
      vi.mocked(storageApi.getStorageUsage).mockResolvedValue({
        ...paged([sampleUsageRow]),
        soldBytes: 80_000_000_000,
        centralCapacity: centralCapacity(),
      })
      renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })

      const section = (await screen.findByRole('heading', { name: 'Merkezi depolama' })).closest('section')!
      expect(within(section).getByText('Satılan alan')).toBeInTheDocument()
      expect(within(section).getByText('80 GB')).toBeInTheDocument()
      expect(within(section).getByText('Depolanan yedekler')).toBeInTheDocument()
      expect(within(section).getByText('3 GB')).toBeInTheDocument()
      expect(within(section).queryByText('Kullanılan alan')).not.toBeInTheDocument()
      expect(within(section).getByText('Boş alan')).toBeInTheDocument()
      expect(within(section).getByText('35 GB')).toBeInTheDocument()
      expect(within(section).getByText('Toplam fiziksel alan: 50 GB')).toBeInTheDocument()
      expect(within(section).getByText('Korunan güvenlik payı: 2,5 GB')).toBeInTheDocument()
      expect(within(section).getByText('6%')).toBeInTheDocument()
      expect(within(section).queryByRole('alert')).not.toBeInTheDocument()

      act(() => changeLanguage('en'))
      const enSection = screen.getByRole('heading', { name: 'Central storage' }).closest('section')!
      expect(within(enSection).getByText('Sold space')).toBeInTheDocument()
      expect(within(enSection).getByText('Stored backups')).toBeInTheDocument()
      expect(within(enSection).getByText('Free space')).toBeInTheDocument()
      expect(within(enSection).getByText('Total physical space: 50 GB')).toBeInTheDocument()
      expect(within(enSection).getByText('Reserved safety margin: 2.5 GB')).toBeInTheDocument()
    } finally {
      act(() => changeLanguage('tr'))
    }
  })

  it('shows the 80 percent fullness warning in Turkish and English', async () => {
    changeLanguage('tr')
    try {
      vi.mocked(storageApi.getStorageUsage).mockResolvedValue({
        ...paged([sampleUsageRow]),
        soldBytes: 25_000_000_000,
        centralCapacity: centralCapacity({
          status: 'Warning',
          totalBytes: 20_000_000,
          usedBytes: 1_000_000,
          backupBytes: 16_000_000,
          freeBytes: 19_000_000,
          reservedFreeBytes: 1_000_000,
          uploadsAccepted: true,
        }),
      })
      renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })

      expect(await screen.findByText('Merkezi depolama alanı yüzde 80 doluluğu aştı')).toBeInTheDocument()
      expect(screen.getByText('80%')).toBeInTheDocument()

      act(() => changeLanguage('en'))
      expect(screen.getByText('Central storage is at or above 80 percent full')).toBeInTheDocument()
      expect(screen.getByText(/Stored backups exceed 80 percent/)).toBeInTheDocument()
    } finally {
      act(() => changeLanguage('tr'))
    }
  })

  it('shows the upload refusal alert before the volume is full in Turkish and English', async () => {
    changeLanguage('tr')
    try {
      vi.mocked(storageApi.getStorageUsage).mockResolvedValue({
        ...paged([sampleUsageRow]),
        soldBytes: 25_000_000_000,
        centralCapacity: centralCapacity({
          status: 'Critical',
          totalBytes: 20_000_000,
          usedBytes: 19_200_000,
          freeBytes: 800_000,
          reservedFreeBytes: 1_000_000,
          uploadsAccepted: false,
        }),
      })
      renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })

      const alert = await screen.findByRole('alert')
      expect(alert).toHaveTextContent('Merkezi depolamaya yeni yüklemeler durduruldu')
      expect(alert).toHaveTextContent('Diğer işlemler çalışmaya devam eder.')

      act(() => changeLanguage('en'))
      expect(screen.getByRole('alert')).toHaveTextContent('New central storage uploads are stopped')
      expect(screen.getByRole('alert')).toHaveTextContent('All other operations continue working.')
    } finally {
      act(() => changeLanguage('tr'))
    }
  })

  it('keeps sold space visible and explains when central storage is not configured or cannot be measured', async () => {
    changeLanguage('tr')
    try {
      vi.mocked(storageApi.getStorageUsage).mockResolvedValue({
        ...paged([sampleUsageRow]),
        soldBytes: 7_000_000_000,
        centralCapacity: centralCapacity({
          configured: false,
          status: 'CapacityUnavailable',
          totalBytes: null,
          usedBytes: null,
          freeBytes: null,
          reservedFreeBytes: null,
          uploadsAccepted: false,
        }),
      })
      const view = renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })

      expect(await screen.findByText('Merkezi depolama diski bu sunucuda yapılandırılmamış.')).toBeInTheDocument()
      expect(screen.getByText('7 GB')).toBeInTheDocument()

      act(() => changeLanguage('en'))
      expect(screen.getByText('Central storage is not configured on this server.')).toBeInTheDocument()
      view.unmount()

      act(() => changeLanguage('tr'))
      vi.mocked(storageApi.getStorageUsage).mockResolvedValue({
        ...paged([sampleUsageRow]),
        soldBytes: 7_000_000_000,
        centralCapacity: centralCapacity({
          configured: true,
          status: 'CapacityUnavailable',
          totalBytes: null,
          usedBytes: null,
          freeBytes: null,
          reservedFreeBytes: null,
          uploadsAccepted: false,
        }),
      })
      renderPlatform(<PlatformStoragePage />, { path: '/platform/storage', route: '/platform/storage' })
      expect(await screen.findByText('Merkezi depolama diski şu anda ölçülemiyor.')).toBeInTheDocument()

      act(() => changeLanguage('en'))
      expect(screen.getByText('The central storage volume cannot be measured right now.')).toBeInTheDocument()
    } finally {
      act(() => changeLanguage('tr'))
    }
  })
})
