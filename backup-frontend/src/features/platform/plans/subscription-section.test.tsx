import { beforeEach, describe, expect, it, vi } from 'vitest'
import { chooseOption } from '@/test/select'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { ApiError } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { changeLanguage, currentLocale } from '@/lib/i18n/runtime'
import { setViewport } from '@/test/viewport'
import * as api from '../api'
import { paged, renderPlatform } from '../test-utils'
import { systemPlan, makePlan, makeSubscription } from './test-fixtures'
import { axeViolations } from '@/test/axe'
import { SubscriptionSection } from './subscription-section'
import type { Subscription } from './types'

vi.mock('../api')

const five = makePlan()
const fifty = makePlan({ planId: 'plan-50', name: 'Kurumsal 50', storageLimitBytes: 50_000_000_000 })
const active = makeSubscription()

function mount(path = '/platform/tenants/tenant-a', editable = true) {
  return renderPlatform(<SubscriptionSection tenantId="tenant-a" tenantName="Acme A.Ş." editable={editable} />, { path, route: '/platform/tenants/:tenantId' })
}

function serve(current: Subscription | null, history: Subscription[] = current ? [current] : []) {
  vi.mocked(api.getTenantSubscription).mockResolvedValue({ tenantId: 'tenant-a', subscription: current })
  vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged(history, { pageSize: 10 }))
}

const section = async () => within(await screen.findByRole('region', { name: 'Plan ve kota' }))
async function primaryActions() {
  const region = await section()
  await waitFor(() => expect(region.queryByText(/Yükleniyor/)).not.toBeInTheDocument())
  return region.queryAllByRole('button').filter((button) => !button.closest('details') && button.textContent !== 'Teknik ayrıntılar').map((button) => button.textContent)
}
async function otherActions() {
  const region = await section()
  const disclosure = region.queryByText('Diğer işlemler')
  if (!disclosure) return []
  await userEvent.click(disclosure)
  return within(disclosure.closest('details')!).getAllByRole('button').map((button) => button.textContent)
}
async function openOthers() { await userEvent.click((await section()).getByText('Diğer işlemler')) }
const dialogByName = async () => screen.findByRole('dialog')
const confirmByName = async () => screen.findByRole('alertdialog')
async function pickPlan(dialog: HTMLElement, name: string) {
  const picker = within(dialog).getByRole('combobox', { name: 'Plan' })
  fireEvent.change(picker, { target: { value: name } })
  fireEvent.click(await screen.findByRole('option', { name: new RegExp(name) }))
  return picker
}
async function pickOverride(dialog: HTMLElement, name: RegExp) {
  await userEvent.click(within(dialog).getByRole('combobox', { name: /(?:override|özel depolama limiti)/i }))
  fireEvent.click(await screen.findByRole('option', { name }))
}
async function pickEndDay(dialog: HTMLElement, iso: string) {
  await userEvent.click(within(dialog).getByLabelText(/Bitiş tarihi/))
  const region = within(await screen.findByRole('region', { name: 'Tarih' }))
  const [year, month, day] = iso.split('-').map(Number)
  const label = new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'full' }).format(new Date(year!, month! - 1, day!))
  for (let i = 0; i < 60; i++) {
    const button = region.queryByRole('button', { name: label })
    if (button) { await userEvent.click(button); return }
    await userEvent.click(region.getByRole('button', { name: /Sonraki ay/ }))
  }
  throw new Error(`day not found: ${label}`)
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getPlans).mockResolvedValue(paged([five, fifty, systemPlan]))
  serve(active)
})

describe('subscription section states', () => {
  it('shows loading, an error and the authorization state', async () => {
    vi.mocked(api.getTenantSubscription).mockReturnValue(new Promise(() => undefined))
    const first = mount()
    expect(await screen.findByRole('status')).toHaveTextContent('Yükleniyor')
    first.unmount()
    vi.mocked(api.getTenantSubscription).mockRejectedValue(new ApiError(500))
    const second = mount()
    expect(await screen.findByRole('alert')).toHaveTextContent('Sunucu isteği tamamlayamadı')
    second.unmount()
    vi.mocked(api.getTenantSubscription).mockRejectedValue(new ApiError(403))
    mount()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu alan için yetkiniz yok')
  })

  it('shows an explicit empty state for a workspace without subscription, with only the assign action', async () => {
    serve(null)
    mount()
    expect(await screen.findByText('Bu çalışma alanı için henüz bir plan atanmadı.')).toBeInTheDocument()
    expect(await primaryActions()).toEqual(['Plan ata'])
    expect(await otherActions()).toEqual([])
    expect(api.getSubscriptionHistory).not.toHaveBeenCalled()
  })
  it('is view-only on a phone even when editable is left at its default', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByText('Etkin')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Planı değiştir' })).not.toBeInTheDocument()
    expect(screen.queryByText('Diğer işlemler')).not.toBeInTheDocument()
  })
  it('hides plan mutation controls when editable is false while keeping current plan and history visible', async () => {
    const first = mount('/platform/tenants/tenant-a', false)
    const region = await section()
    expect(await region.findByText('Etkin')).toBeVisible()
    expect(region.getByText('5 GB')).toBeVisible()
    expect(await screen.findByRole('table', { name: 'Abonelik geçmişi' })).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Planı değiştir' })).not.toBeInTheDocument()
    expect(screen.queryByText('Diğer işlemler')).not.toBeInTheDocument()
    first.unmount()
    serve(null)
    mount('/platform/tenants/tenant-a', false)
    expect(await screen.findByText('Bu çalışma alanı için henüz bir plan atanmadı.')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Plan ata' })).not.toBeInTheDocument()
  })
})

describe('subscription summary', () => {
  it('shows plan, status and limit source; exact values stay collapsed and copyable', async () => {
    mount()
    const region = await section()
    const badge = await region.findByText('Etkin')
    expect(badge).toBeVisible()
    expect(badge.closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(region.getAllByText('5 GB').length).toBeGreaterThan(0)
    expect(region.getByText('Limit kaynağı').nextElementSibling).toHaveTextContent('Plan')
    expect(region.queryAllByText(/5\.000\.000\.000 bayt/)).toHaveLength(0)
    await userEvent.click(region.getAllByRole('button', { name: 'Teknik ayrıntılar' })[0]!)
    const details = within(region.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(details.getAllByText(/5\.000\.000\.000 bayt/).length).toBeGreaterThan(0)
    expect(details.getByText(/Platform Operatörü/)).toBeVisible()
    expect(details.getByText(/sub-1/)).toBeVisible()
    expect(details.getByRole('button', { name: /kopyala/i })).toBeVisible()
  })

  it('reports an override as the limit source', async () => {
    serve(makeSubscription({ storageLimitOverride: { kind: 'limited', bytes: 2_500_000_000 }, effectiveStorageLimit: { unlimited: false, bytes: 2_500_000_000, source: 'override' } }))
    mount()
    const region = await section()
    await region.findByText('Etkin')
    expect(region.getByText('Limit kaynağı').nextElementSibling).toHaveTextContent(/(?:Override|Özel limit)/)
    await userEvent.click(region.getAllByRole('button', { name: 'Teknik ayrıntılar' })[0]!)
    expect(within(region.getByRole('region', { name: 'Teknik ayrıntılar' })).getAllByText(/2\.500\.000\.000 bayt/)[0]!).toBeVisible()
  })

  it('shows unlimited and system-assigned migration subscriptions', async () => {
    serve(makeSubscription({ planName: 'Sistem Planı', planStorageLimitBytes: null, effectiveStorageLimit: { unlimited: true, bytes: null, source: 'plan' }, assignedByUserId: null, assignedByDisplayName: null }))
    mount()
    const region = await section()
    expect(await region.findByText('Sistem Planı')).toBeVisible()
    await userEvent.click(region.getAllByRole('button', { name: 'Teknik ayrıntılar' })[0]!)
    expect(within(region.getByRole('region', { name: 'Teknik ayrıntılar' })).getByText(/Sistem \(geçiş\)/)).toBeVisible()
  })

  it.each([
    ['Active', ['Planı değiştir'], ['Askıya al', 'Özel limit', 'Planı kaldır']],
    ['Suspended', ['Yeniden etkinleştir'], ['Planı değiştir', 'Özel limit', 'Planı kaldır']],
    ['Expired', ['Plan ata'], []],
  ] as const)('%s offers exactly the valid actions, one primary and the rest under "Diğer işlemler"', async (status, primary, others) => {
    serve(makeSubscription({ status }))
    mount()
    await screen.findByText('Abonelik geçmişi')
    expect(await primaryActions()).toEqual(primary)
    expect(await otherActions()).toEqual(others)
  })

  it('explains that an expired subscription only allows a new plan', async () => {
    serve(makeSubscription({ status: 'Expired' }))
    mount()
    expect(await screen.findByText('Abonelik süresi doldu. Yeni bir plan atayabilirsiniz.')).toBeVisible()
  })
})

describe('subscription history', () => {
  it('renders history in a DataTable with StatusBadge, dates and collapsed details, and paginates through the URL', async () => {
    const superseded = makeSubscription({ subscriptionId: 'sub-0', planId: 'plan-1', planName: '1 GB', planStorageLimitBytes: 1_000_000_000, status: 'Superseded', endsAt: '2026-10-03T10:00:00Z', effectiveStorageLimit: { unlimited: false, bytes: 1_000_000_000, source: 'plan' } })
    vi.mocked(api.getTenantSubscription).mockResolvedValue({ tenantId: 'tenant-a', subscription: active })
    vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged([active, superseded], { totalCount: 22, pageSize: 10 }))
    mount('/platform/tenants/tenant-a?subscription-page=2')
    const table = await screen.findByRole('table', { name: 'Abonelik geçmişi' })
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows).toHaveLength(2)
    expect(within(rows[0]!).getByText('5 GB')).toBeVisible()
    expect(within(rows[0]!).getByText('Etkin').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(within(rows[0]!).getByText(formatDateTime(active.startsAt))).toBeVisible()
    expect(within(rows[0]!).getByText('Süresiz')).toBeVisible()
    expect(within(rows[1]!).getByText('1 GB')).toBeVisible()
    expect(within(rows[1]!).getByText('Değiştirildi').closest('[data-variant]')).not.toBeNull()
    expect(within(rows[1]!).getByText(formatDateTime(superseded.endsAt!))).toBeVisible()
    expect(within(rows[1]!).queryByText('sub-0')).toBeNull()
    await userEvent.click(within(rows[1]!).getByRole('button', { name: /İşlemler/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const details = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText(/1\.000\.000\.000 bayt/)).toBeVisible()
    expect(details.getByText(/sub-0/)).toBeVisible()
    await userEvent.click(screen.getAllByRole('button', { name: 'Kapat' })[0]!)
    expect(api.getSubscriptionHistory).toHaveBeenCalledWith('tenant-a', { page: 2, pageSize: 10 }, expect.any(AbortSignal))
    expect(screen.getByText('11-20 / 22 kayıt')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('subscription-page=3'))
  })
})

describe('subscription history list', () => {
  const lastQuery = () => vi.mocked(api.getSubscriptionHistory).mock.lastCall?.[1]

  it('sends search, column-header sorting on desktop, and page with the history page size', async () => {
    vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged([active], { totalCount: 22, pageSize: 10 }))
    const user = userEvent.setup()
    mount()
    const table = await screen.findByRole('table', { name: 'Abonelik geçmişi' })
    expect(lastQuery()).toEqual({ page: 1, pageSize: 10 })
    await user.type(screen.getByRole('searchbox', { name: 'Plan ara' }), 'kurumsal')
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10, search: 'kurumsal' }))
    await user.click(within(table).getByRole('button', { name: 'Plan' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10, search: 'kurumsal', sort: 'plan', dir: 'asc' }))
    await user.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(lastQuery()).toMatchObject({ search: 'kurumsal', sort: 'plan', page: 2 }))
  })

  it('filters by status through the server and clears it back', async () => {
    vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged([active], { totalCount: 1, pageSize: 10 }))
    const user = userEvent.setup()
    mount()
    await screen.findByRole('table', { name: 'Abonelik geçmişi' })
    const facet = () => screen.getAllByRole('button', { name: /Durum/ }).find(button => button.getAttribute('aria-haspopup') === 'dialog')!
    await user.click(facet())
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Etkin' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10, status: 'Active' }))
    await user.click(facet())
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Tüm durumlar' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10 }))
  })

  it('has no axe violations with the history table', async () => {
    setViewport(true)
    serve(active)
    const { container } = mount()
    await screen.findByRole('table', { name: 'Abonelik geçmişi' })
    expect(await axeViolations(container)).toEqual([])
  })

  it('sorts via SortMenu on mobile screens', async () => {
    setViewport(false)
    vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged([active], { totalCount: 22, pageSize: 10 }))
    const user = userEvent.setup()
    mount()
    await screen.findByRole('list', { name: 'Abonelik geçmişi' })
    expect(screen.queryByRole('table')).toBeNull()
    await chooseOption(user, screen.getByRole('combobox', { name: 'Sırala' }), 'Plan, artan')
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10, sort: 'plan', dir: 'asc' }))
  })

  it('offers clearing the search when nothing matches', async () => {
    vi.mocked(api.getSubscriptionHistory).mockResolvedValue(paged([], { pageSize: 10 }))
    const user = userEvent.setup()
    mount('/platform/tenants/tenant-a?subscription-search=zzz')
    await screen.findByText('Filtrelere uygun kayıt bulunamadı.')
    await user.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(lastQuery()).toEqual({ page: 1, pageSize: 10 }))
  })
})

describe('assign and change plan', () => {
  it('assigns a plan by searching its name; hides system plans until asked', async () => {
    serve(null)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    const picker = within(dialog).getByRole('combobox', { name: 'Plan' })
    fireEvent.change(picker, { target: { value: 'Kurum' } })
    await waitFor(() => expect(api.getPlans).toHaveBeenLastCalledWith({ enabled: 'true', search: 'Kurum', page: 1, pageSize: 100 }, expect.any(AbortSignal)))
    expect(await screen.findByRole('option', { name: /Kurumsal 50/ })).toHaveTextContent('50 GB')
    expect(screen.queryByRole('option', { name: /Sistem Planı/ })).not.toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Sistem planlarını göster' }))
    fireEvent.click(picker)
    expect(await screen.findByRole('option', { name: /Sistem Planı/ })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('option', { name: /Kurumsal 50/ }))
    expect(picker).toHaveValue('Kurumsal 50')
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({ outcome: 'assigned', subscription: makeSubscription({ planId: 'plan-50', planName: 'Kurumsal 50' }), previousSubscriptionId: null })
    serve(makeSubscription({ planId: 'plan-50', planName: 'Kurumsal 50', planStorageLimitBytes: 50_000_000_000, effectiveStorageLimit: { unlimited: false, bytes: 50_000_000_000, source: 'plan' } }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-a', { planId: 'plan-50' }))
    const region = await section()
    await userEvent.click(region.getAllByRole('button', { name: 'Teknik ayrıntılar' })[0]!)
    expect(within(region.getByRole('region', { name: 'Teknik ayrıntılar' })).getAllByText(/50\.000\.000\.000 bayt/)[0]!).toBeVisible()
    expect(region.getAllByText('Kurumsal 50').length).toBeGreaterThan(0)
  })

  it('shows storage limit and workspace count in plan options, with a system marker for system plans', async () => {
    serve(null)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    const picker = within(dialog).getByRole('combobox', { name: 'Plan' })
    fireEvent.click(picker)
    const corporate = await screen.findByRole('option', { name: /Kurumsal 50/ })
    expect(corporate).toHaveTextContent('50 GB')
    expect(corporate).toHaveTextContent('çalışma alanı')
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Sistem planlarını göster' }))
    fireEvent.click(picker)
    const legacy = await screen.findByRole('option', { name: /Sistem Planı/ })
    expect(legacy).toHaveTextContent('Sistem planı')
    expect(legacy).toHaveTextContent('Sınırsız')
  })
  it('lists plan options from the smallest storage limit to the largest', async () => {
    serve(null)
    vi.mocked(api.getPlans).mockResolvedValue(paged([
      makePlan({ planId: 'plan-1000', name: '1000 GB', storageLimitBytes: 1_000_000_000_000 }),
      makePlan({ planId: 'plan-2', name: '2 GB', storageLimitBytes: 2_000_000_000 }),
      makePlan({ planId: 'plan-10', name: '10 GB', storageLimitBytes: 10_000_000_000 }),
      makePlan({ planId: 'plan-1', name: '1 GB', storageLimitBytes: 1_000_000_000 }),
      makePlan({ planId: 'plan-5', name: '5 GB', storageLimitBytes: 5_000_000_000 }),
      systemPlan,
    ]))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Sistem planlarını göster' }))
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    const options = await screen.findAllByRole('option')
    expect(options.map(option => option.querySelector('span > span')?.textContent)).toEqual(['1 GB', '2 GB', '5 GB', '10 GB', '1000 GB', 'Sistem Planı'])
  })
  it('shows at most two decimals in the plan picker display text', async () => {
    serve(null)
    vi.mocked(api.getPlans).mockResolvedValue(paged([makePlan({ planId: 'plan-frac', name: 'GiB plan', storageLimitBytes: 1_073_741_824 })]))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    expect(await screen.findByRole('option', { name: /GiB plan/ })).toHaveTextContent('1,07 GB')
  })

  it('blocks submitting until a plan is picked', async () => {
    serve(null)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    expect(within(dialog).getByRole('button', { name: 'Plan ata' })).toBeDisabled()
  })

  it('translates the plan picker placeholder', async () => {
    changeLanguage('en')
    serve(null)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Assign plan' }))
    expect(within(await dialogByName()).getByPlaceholderText('Select a plan')).toBeInTheDocument()
  })

  it('sends an exact-byte override and an ISO end date', async () => {
    serve(null)
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({ outcome: 'assigned', subscription: active, previousSubscriptionId: null })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    await pickPlan(dialog, '5 GB')
    await pickOverride(dialog, /Sınırlı|Limited/)
    await userEvent.type(within(dialog).getByLabelText(/(?:Override|Özel limit) boyutu/), '1,5')
    await pickEndDay(dialog, '2030-01-02')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-a', {
      planId: 'plan-5', storageLimitOverride: { kind: 'limited', bytes: 1_500_000_000 }, endsAt: '2030-01-02T20:59:59.999Z',
    }))
  })

  it('sends an unlimited override and validates the limited override locally', async () => {
    serve(null)
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({ outcome: 'assigned', subscription: active, previousSubscriptionId: null })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    await pickPlan(dialog, '5 GB')
    await pickOverride(dialog, /Sınırlı|Limited/)
    await userEvent.type(within(dialog).getByLabelText(/(?:Override|Özel limit) boyutu/), 'abc')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    expect(await within(dialog).findByText(/en fazla 3 ondalık/)).toBeInTheDocument()
    expect(api.assignSubscriptionPlan).not.toHaveBeenCalled()
    await pickOverride(dialog, /Sınırsız|Unlimited/)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-a', { planId: 'plan-5', storageLimitOverride: { kind: 'unlimited' } }))
  })

  it('changes plan: the current plan is not offered, the previous subscription becomes "Değiştirildi" and the history shows it afterwards', async () => {
    const next = makeSubscription({ subscriptionId: 'sub-2', planId: 'plan-50', planName: 'Kurumsal 50', planStorageLimitBytes: 50_000_000_000, effectiveStorageLimit: { unlimited: false, bytes: 50_000_000_000, source: 'plan' } })
    const old = { ...active, status: 'Superseded' as const, endsAt: '2026-10-07T10:00:00Z' }
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({ outcome: 'changed', subscription: next, previousSubscriptionId: 'sub-1' })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Planı değiştir' }))
    const dialog = await dialogByName()
    expect(dialog).toHaveTextContent('Değiştirildi')
    expect(dialog).toHaveTextContent(/(?:Override|Özel limit) yeni plana taşınmaz/)
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    expect(await screen.findByRole('option', { name: /Kurumsal 50/ })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: /^5 GB/ })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('option', { name: /Kurumsal 50/ }))
    serve(next, [next, old])
    await userEvent.click(within(dialog).getByRole('button', { name: 'Planı değiştir' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-a', { planId: 'plan-50' }))
    const table = await screen.findByRole('table', { name: 'Abonelik geçmişi' })
    await waitFor(() => expect(within(table).getByText('Değiştirildi')).toBeInTheDocument())
    expect(within(table).getAllByRole('row').slice(1)).toHaveLength(2)
  })

  it('offers the previous plan again after an expired subscription', async () => {
    serve(makeSubscription({ status: 'Expired' }))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Plan ata' }))
    const dialog = await dialogByName()
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    expect(await screen.findByRole('option', { name: /^5 GB/ })).toBeInTheDocument()
  })

  it.each([
    ['plan_disabled', 'Bu plan devre dışı; yeni atamalarda seçilemez.', 'Etkin bir plan seçin.'],
    ['plan_already_assigned', 'Çalışma alanı zaten bu planı kullanıyor.', 'Farklı bir plan seçin.'],
  ])('shows the %s conflict with what happened, the data impact and the next action', async (code, what, action) => {
    vi.mocked(api.assignSubscriptionPlan).mockRejectedValue(new ApiError(409, { error: code }))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Planı değiştir' }))
    const dialog = await dialogByName()
    await pickPlan(dialog, 'Kurumsal 50')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Planı değiştir' }))
    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveTextContent(what)
    expect(alert).toHaveTextContent(action)
    expect(within(alert).queryByText('Teknik ayrıntılar')).not.toBeInTheDocument()
    expect(within(alert).queryByText(code)).not.toBeInTheDocument()
  })
})

describe('suspend, resume and override', () => {
  it('suspends after a plain consequence dialog and then offers resume instead', async () => {
    const suspended = { ...active, status: 'Suspended' as const }
    vi.mocked(api.suspendSubscription).mockResolvedValue(suspended)
    mount()
    await screen.findByText('Abonelik geçmişi')
    await openOthers()
    await userEvent.click(screen.getByRole('button', { name: 'Askıya al' }))
    const dialog = await confirmByName()
    expect(dialog).toHaveTextContent('Abonelik askıya alınsın mı?')
    expect(dialog).toHaveTextContent('Ne olacak?')
    expect(dialog).toHaveTextContent('Kimleri etkiler?')
    expect(dialog).toHaveTextContent('Geri alınabilir mi?')
    expect(within(dialog).queryByRole('textbox')).not.toBeInTheDocument()
    expect(api.suspendSubscription).not.toHaveBeenCalled()
    serve(suspended)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Askıya al' }))
    await waitFor(() => expect(api.suspendSubscription).toHaveBeenCalledWith('tenant-a'))
    expect(await screen.findByRole('button', { name: 'Yeniden etkinleştir' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Askıya al' })).not.toBeInTheDocument()
    expect(screen.getAllByText('Askıda').length).toBeGreaterThan(0)
  })

  it('removes the plan only after a consequence dialog and then offers assigning a plan', async () => {
    const removed = { ...active, status: 'Expired' as const }
    vi.mocked(api.removeSubscription).mockResolvedValue(removed)
    mount()
    await screen.findByText('Abonelik geçmişi')
    await openOthers()
    await userEvent.click(screen.getByRole('button', { name: 'Planı kaldır' }))
    const dialog = await confirmByName()
    expect(dialog).toHaveTextContent('Plan kaldırılsın mı?')
    expect(dialog).toHaveTextContent('yedek silme geri sayımı başlar')
    expect(api.removeSubscription).not.toHaveBeenCalled()
    serve(removed)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Planı kaldır' }))
    await waitFor(() => expect(api.removeSubscription).toHaveBeenCalledWith('tenant-a'))
    expect(await screen.findByRole('button', { name: 'Plan ata' })).toBeInTheDocument()
  })

  it('resumes a suspended subscription after a plain consequence dialog', async () => {
    serve({ ...active, status: 'Suspended' })
    vi.mocked(api.resumeSubscription).mockResolvedValue(active)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Yeniden etkinleştir' }))
    const dialog = await confirmByName()
    expect(dialog).toHaveTextContent('Geri alınabilir mi?')
    expect(api.resumeSubscription).not.toHaveBeenCalled()
    serve(active)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Yeniden etkinleştir' }))
    await waitFor(() => expect(api.resumeSubscription).toHaveBeenCalledWith('tenant-a'))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
    await screen.findByText('Abonelik geçmişi')
    await openOthers()
    expect(screen.getByRole('button', { name: 'Askıya al' })).toBeInTheDocument()
  })

  it.each([
    ['subscription_not_active', 'Abonelik etkin değil; askıya alınamaz.'],
    ['subscription_not_open', 'Abonelik sona ermiş; yalnızca yeni bir plan atanabilir.'],
  ])('shows the stale %s suspend conflict with a next action and refreshes the view', async (code, what) => {
    vi.mocked(api.suspendSubscription).mockRejectedValue(new ApiError(409, { error: code }))
    mount()
    await screen.findByText('Abonelik geçmişi')
    await openOthers()
    await userEvent.click(screen.getByRole('button', { name: 'Askıya al' }))
    const dialog = await confirmByName()
    const calls = vi.mocked(api.getTenantSubscription).mock.calls.length
    await userEvent.click(within(dialog).getByRole('button', { name: 'Askıya al' }))
    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveTextContent(what)
    await waitFor(() => expect(vi.mocked(api.getTenantSubscription).mock.calls.length).toBeGreaterThan(calls))
  })

  it('shows the not-suspended resume conflict', async () => {
    serve({ ...active, status: 'Suspended' })
    vi.mocked(api.resumeSubscription).mockRejectedValue(new ApiError(409, { error: 'subscription_not_suspended' }))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Yeniden etkinleştir' }))
    const dialog = await confirmByName()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Yeniden etkinleştir' }))
    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveTextContent('Abonelik askıda değil; yeniden etkinleştirilemez.')
  })

  async function openOverride() {
    await screen.findByText('Abonelik geçmişi')
    await openOthers()
    await userEvent.click(screen.getByRole('button', { name: 'Özel limit' }))
    return confirmByName()
  }

  it('sets a limited override with exact bytes after a consequence dialog, prefilled from the current override', async () => {
    serve(makeSubscription({ storageLimitOverride: { kind: 'limited', bytes: 2_500_000_000 }, effectiveStorageLimit: { unlimited: false, bytes: 2_500_000_000, source: 'override' } }))
    vi.mocked(api.setStorageLimitOverride).mockResolvedValue(active)
    mount()
    const dialog = await openOverride()
    expect(dialog).toHaveTextContent('Ne olacak?')
    expect(dialog).toHaveTextContent('Kimleri etkiler?')
    expect(dialog).toHaveTextContent('Geri alınabilir mi?')
    const size = within(dialog).getByLabelText(/(?:Override|Özel limit) boyutu/)
    expect(size).toHaveValue('2,5')
    await userEvent.clear(size)
    await userEvent.type(size, '3')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.setStorageLimitOverride).toHaveBeenCalledWith('tenant-a', { kind: 'limited', bytes: 3_000_000_000 }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
  })

  it('validates a limited override locally before sending', async () => {
    mount()
    const dialog = await openOverride()
    await pickOverride(dialog, /Sınırlı|Limited/)
    await userEvent.type(within(dialog).getByLabelText(/(?:Override|Özel limit) boyutu/), 'abc')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    expect(await within(dialog).findByText(/en fazla 3 ondalık/)).toBeInTheDocument()
    expect(api.setStorageLimitOverride).not.toHaveBeenCalled()
  })

  it.each([['unlimited', { kind: 'unlimited' }], ['none', { kind: 'none' }]] as const)('sets the %s override without bytes', async (kind, body) => {
    serve(kind === 'none' ? makeSubscription({ storageLimitOverride: { kind: 'unlimited', bytes: null }, effectiveStorageLimit: { unlimited: true, bytes: null, source: 'override' } }) : active)
    vi.mocked(api.setStorageLimitOverride).mockResolvedValue(active)
    mount()
    const dialog = await openOverride()
    await pickOverride(dialog, kind === 'unlimited' ? /Sınırsız|Unlimited/ : /Yok|None/)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.setStorageLimitOverride).toHaveBeenCalledWith('tenant-a', body))
  })

  it('shows the not-open override conflict with the next action', async () => {
    vi.mocked(api.setStorageLimitOverride).mockRejectedValue(new ApiError(409, { error: 'subscription_not_open' }))
    mount()
    const dialog = await openOverride()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveTextContent('Abonelik sona ermiş')
    expect(alert).toHaveTextContent('Yeni bir plan atayın.')
  })
})
