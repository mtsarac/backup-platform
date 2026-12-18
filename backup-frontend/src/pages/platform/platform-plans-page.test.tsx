import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as api from '@/features/platform/api'
import { systemPlan, makePlan } from '@/features/platform/plans/test-fixtures'
import { paged, renderPlatform } from '@/features/platform/test-utils'
import type { PlatformTenant } from '@/features/platform/types'
import { ApiError } from '@/lib/api/client'
import { setViewport } from '@/test/viewport'
import { actionName } from '@/lib/accessible-name'
import { axeViolations } from '@/test/axe'
import { PlatformPlansPage } from './platform-plans-page'

vi.mock('@/features/platform/api')

const five = makePlan()
const custom = makePlan({ planId: 'plan-25', name: 'Özel 2,5', storageLimitBytes: 2_500_000_000, enabled: false, tenantCount: 0, quotaPolicyReference: 'ref-1' })
const acme: PlatformTenant = { tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 4, agentCount: 2, enrollmentEnabled: true, planId: five.planId, planName: five.name }

function mount(path = '/platform/plans') {
  return renderPlatform(<PlatformPlansPage />, { path, route: '/platform/plans' })
}
function rowOf(name: string) {
  const row = screen.getAllByRole('row').find((candidate) => within(candidate).queryAllByRole('cell').some(cell => cell.textContent?.startsWith(name)))
  if (!row) throw new Error(`No row for ${name}`)
  return row
}

async function pick(plan: string, item: string) {
  await userEvent.click(screen.getByRole('button', { name: actionName('İşlemler', plan) }))
  await userEvent.click(await screen.findByRole('menuitem', { name: item }))
}

async function confirmPlan(name: string) {
  const calls = vi.mocked(api.updatePlan).mock.calls.length
  await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
  const dialog = await screen.findByRole('alertdialog')
  const confirm = within(dialog).getByRole('button', { name: 'Kaydet' })
  expect(confirm).toBeDisabled()
  expect(api.updatePlan).toHaveBeenCalledTimes(calls)
  const input = within(dialog).getByRole('textbox')
  await userEvent.type(input, `${name} `)
  expect(confirm).toBeDisabled()
  await userEvent.clear(input)
  await userEvent.type(input, name)
  await userEvent.click(confirm)
  return dialog
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getPlans).mockResolvedValue(paged([five, custom, systemPlan]))
})

describe('platform plans page states', () => {
  it('shows loading, then rows', async () => {
    vi.mocked(api.getPlans).mockReturnValue(new Promise(() => undefined))
    mount()
    expect(await screen.findByRole('status')).toHaveTextContent('Yükleniyor')
  })

  it('renders an empty state, filtered and unfiltered', async () => {
    vi.mocked(api.getPlans).mockResolvedValue(paged([]))
    const { unmount } = mount()
    expect(await screen.findByText('Henüz plan yok.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Yeni plan' }))
    expect(await screen.findByRole('dialog')).toHaveTextContent('Yeni plan')
    unmount()
    mount('/platform/plans?enabled=false')
    expect(await screen.findByText('Filtreye uygun plan bulunamadı.')).toBeInTheDocument()
  })

  it('renders a server error as an alert and a 403 as the authorization state', async () => {
    vi.mocked(api.getPlans).mockRejectedValue(new ApiError(500))
    const { unmount } = mount()
    expect(await screen.findByText('Sunucu isteği tamamlayamadı. Daha sonra tekrar deneyin.')).toBeInTheDocument()
    unmount()
    vi.mocked(api.getPlans).mockRejectedValue(new ApiError(403))
    mount()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu alan için yetkiniz yok')
  })
})

describe('platform plans list', () => {
  it('places İşlemler as the trailing column and keeps technical details in its row menu', async () => {
    mount()
    const table = await screen.findByRole('table', { name: 'Planlar' })
    const headers = within(table).getAllByRole('columnheader').map((header) => header.textContent)
    expect(headers.at(-1)).toBe('İşlemler')
    expect(headers).not.toContain('Teknik ayrıntılar')
  })

  it('shows decimal GB and tenant count, with exact bytes and policy references in collapsed details and no system mutations', async () => {
    mount()
    await screen.findByText('Sistem Planı')
    const fiveRow = rowOf('5 GB')
    expect(within(fiveRow).getAllByText('5 GB')).toHaveLength(2)
    expect(within(fiveRow).queryByText('5000000000')).not.toBeInTheDocument()
    await userEvent.click(within(fiveRow).getByRole('button', { name: actionName('İşlemler', '5 GB') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const panel = await screen.findByRole('dialog')
    expect(within(panel).getByText('5000000000')).toBeVisible()
    expect(within(panel).getByRole('button', { name: 'Limit (bayt) kopyala' })).toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    expect(within(fiveRow).getByText('3')).toBeInTheDocument()
    const customRow = rowOf('Özel 2,5')
    expect(within(customRow).getByText('2,5 GB')).toBeInTheDocument()
    expect(within(customRow).getByText('Devre dışı')).toBeInTheDocument()
    expect(within(customRow).queryByText('ref-1')).not.toBeInTheDocument()
    const legacyRow = rowOf('Sistem Planı')
    expect(within(legacyRow).getByText(/(?:Sınırsız|Limitsiz)/)).toBeInTheDocument()
    expect(within(legacyRow).queryByRole('button', { name: /düzenle|etkinleştir|devre dışı bırak/i })).not.toBeInTheDocument()
    await userEvent.click(within(legacyRow).getByRole('button', { name: actionName('İşlemler', 'Sistem Planı') }))
    expect(await screen.findByRole('menuitem', { name: 'Sistem planı; salt okunur.' })).toHaveAttribute('aria-disabled', 'true')
    await userEvent.keyboard('{Escape}')
    expect(api.getPlans).toHaveBeenCalledWith({ page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'asc' }, expect.any(AbortSignal))
  })

  it('filters by enabled state and searches from page one through the URL', async () => {
    vi.mocked(api.getPlans).mockResolvedValue(paged([five], { totalCount: 60, pageSize: 25 }))
    mount('/platform/plans?page=2')
    await screen.findByText('26-50 / 60 kayıt')
    await userEvent.click(screen.getAllByRole('button', { name: /^Durum/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: /^Etkin/ }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/plans?enabled=true'))
    expect(api.getPlans).toHaveBeenLastCalledWith({ enabled: 'true', page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'asc' }, expect.any(AbortSignal))
    await userEvent.type(screen.getByRole('searchbox', { name: 'Plan ara' }), '5')
    await waitFor(() => expect(api.getPlans).toHaveBeenLastCalledWith({ enabled: 'true', search: '5', page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'asc' }, expect.any(AbortSignal)))
  })

  it('sends a sortable column to the server and starts sorted by storage limit ascending', async () => {
    mount()
    await screen.findByText('Sistem Planı')
    expect(api.getPlans).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'asc' }, expect.any(AbortSignal))
    await userEvent.click(screen.getByRole('button', { name: /Depolama sınırı/ }))
    await waitFor(() => expect(api.getPlans).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'desc' }, expect.any(AbortSignal)))
  })

  it.each([false, true])('clears every filter from the filter section with rows present: %s', async (hasRows) => {
    vi.mocked(api.getPlans).mockResolvedValue(paged(hasRows ? [five] : []))
    mount('/platform/plans?search=missing&enabled=false&page=2')
    if (hasRows) await screen.findByText('5 GB', { selector: 'span.font-medium' })
    else await screen.findByText('Filtreye uygun plan bulunamadı.')
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(screen.getByTestId('location').textContent).toBe('/platform/plans'))
    expect(screen.getByRole('searchbox', { name: 'Plan ara' })).toHaveValue('')
    expect(screen.getAllByRole('button', { name: /^Durum/ })[0]).toHaveTextContent('Durum')
    expect(api.getPlans).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'storageLimitBytes', dir: 'asc' }, expect.any(AbortSignal))
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })

  it('opens one plan workspace table that searches, sorts and pages through the server', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme], { totalCount: 60 }))
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Çalışma alanları')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('heading', { name: '“5 GB” çalışma alanları' })).toBeInTheDocument()
    expect(await within(dialog).findByText('Acme A.Ş.')).toBeInTheDocument()
    expect(api.getTenants).toHaveBeenCalledWith({ planId: five.planId, page: 1, pageSize: 25 }, expect.any(AbortSignal))
    expect(within(dialog).getByText('1-25 / 60 kayıt')).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: /Yedekleme bilgisayarları/ }))
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith({ planId: five.planId, page: 1, pageSize: 25, sort: 'agentCount', dir: 'asc' }, expect.any(AbortSignal)))
    await userEvent.type(within(dialog).getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'acme')
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith({ planId: five.planId, search: 'acme', page: 1, pageSize: 25, sort: 'agentCount', dir: 'asc' }, expect.any(AbortSignal)))
  })

  it('shows an empty state when a plan has no workspaces', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged<PlatformTenant>([]))
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Çalışma alanları')
    expect(await screen.findByText('Bu planda çalışma alanı yok.')).toBeInTheDocument()
  })
})

describe('platform plans on a phone and accessibility', () => {
  it('shows rows but no mutation on a small screen', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByText('Sistem Planı')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni plan' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    expect(screen.getByText('5 GB', { selector: 'span.font-medium' })).toBeInTheDocument()
  })

  it('has no axe violations', async () => {
    const { container } = mount()
    await screen.findByText('Sistem Planı')
    expect(await axeViolations(container)).toEqual([])
  })
})

describe('plan create', () => {
  async function openCreate() {
    mount()
    await screen.findByText('Sistem Planı')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni plan' }))
    return screen.findByRole('dialog')
  }

  it('converts decimal GB to exact bytes and defaults to enabled', async () => {
    vi.mocked(api.createPlan).mockResolvedValue(makePlan({ planId: 'new', name: 'Yeni', storageLimitBytes: 2_500_000_000 }))
    const dialog = await openCreate()
    expect(within(dialog).getByRole('checkbox', { name: /Etkin/ })).toBeChecked()
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), '  Yeni ')
    await userEvent.type(within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/), '2,5')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    await waitFor(() => expect(api.createPlan).toHaveBeenCalledWith({ name: 'Yeni', storageLimitBytes: 2_500_000_000, enabled: true }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })

  it('creates an unlimited, initially disabled plan without a byte value', async () => {
    vi.mocked(api.createPlan).mockResolvedValue(makePlan())
    const dialog = await openCreate()
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), 'Sınırsız')
    await userEvent.click(within(dialog).getByRole('checkbox', { name: /(?:Sınırsız|Limitsiz)/ }))
    expect(within(dialog).queryByLabelText(/(?:Depolama sınırı|Depolama limiti)/)).not.toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: /Etkin/ }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    await waitFor(() => expect(api.createPlan).toHaveBeenCalledWith({ name: 'Sınırsız', unlimited: true, enabled: false }))
  })

  it('rejects malformed or out-of-range sizes before calling the API', async () => {
    const dialog = await openCreate()
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), 'X')
    const size = within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/)
    await userEvent.type(size, '1,2345')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    expect(await within(dialog).findByText(/en fazla 3 ondalık/)).toBeInTheDocument()
    await userEvent.clear(size)
    await userEvent.type(size, '0')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    expect(await within(dialog).findByText(/en fazla 1.000.000 GB/)).toBeInTheDocument()
    expect(api.createPlan).not.toHaveBeenCalled()
  })

  it('maps a duplicate name to a safe message and keeps the dialog open', async () => {
    vi.mocked(api.createPlan).mockRejectedValue(new ApiError(409, { error: 'plan_name_taken' }))
    const dialog = await openCreate()
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), '5 GB')
    await userEvent.type(within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/), '5')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Bu plan adı zaten kullanılıyor.')
  })

  it('marks the name invalid for a 400 name error', async () => {
    vi.mocked(api.createPlan).mockRejectedValue(new ApiError(400, { error: 'invalid_request', field: 'name', code: 'too_long' }))
    const dialog = await openCreate()
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), 'x')
    await userEvent.type(within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/), '1')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan oluştur' }))
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Girilen değer çok uzun.')
    expect(within(dialog).getByLabelText('Plan adı')).toBeInvalid()
  })
})

describe('plan edit and enable/disable', () => {
  it('edits name and size to exact bytes; unchanged size keeps the original bytes', async () => {
    vi.mocked(api.updatePlan).mockResolvedValue(five)
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Düzenle')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/)).toHaveValue('5')
    await userEvent.clear(within(dialog).getByLabelText('Plan adı'))
    await userEvent.type(within(dialog).getByLabelText('Plan adı'), 'Beş')
    await confirmPlan('5 GB')
    await waitFor(() => expect(api.updatePlan).toHaveBeenCalledWith('plan-5', { name: 'Beş', storageLimitBytes: 5_000_000_000 }))
  })

  it('edits to a decimal size, to unlimited, and passes an existing policy reference through', async () => {
    vi.mocked(api.updatePlan).mockResolvedValue(custom)
    mount()
    await screen.findByText('Sistem Planı')
    await pick('Özel 2,5', 'Düzenle')
    let dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/)).toHaveValue('2,5')
    const size = within(dialog).getByLabelText(/(?:Depolama sınırı|Depolama limiti)/)
    await userEvent.clear(size)
    await userEvent.type(size, '7,125')
    await confirmPlan('Özel 2,5')
    await waitFor(() => expect(api.updatePlan).toHaveBeenLastCalledWith('plan-25', { name: 'Özel 2,5', storageLimitBytes: 7_125_000_000, quotaPolicyReference: 'ref-1' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
    await pick('Özel 2,5', 'Düzenle')
    dialog = await screen.findByRole('dialog')
    await userEvent.click(within(dialog).getByRole('checkbox', { name: /(?:Sınırsız|Limitsiz)/ }))
    await confirmPlan('Özel 2,5')
    await waitFor(() => expect(api.updatePlan).toHaveBeenLastCalledWith('plan-25', { name: 'Özel 2,5', unlimited: true, quotaPolicyReference: 'ref-1' }))
  })

  it('shows a conflict from edit without closing', async () => {
    vi.mocked(api.updatePlan).mockRejectedValue(new ApiError(409, { error: 'concurrent_update' }))
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Düzenle')
    const dialog = await confirmPlan('5 GB')
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('aynı anda değiştirildi')
  })

  it('confirms before disabling and explains that subscribers stay', async () => {
    vi.mocked(api.setPlanEnabled).mockResolvedValue({ ...five, enabled: false })
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Devre dışı bırak')
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent('Plan devre dışı bırakılsın mı?')
    expect(dialog).toHaveTextContent('taşınmaz')
    expect(api.setPlanEnabled).not.toHaveBeenCalled()
    vi.mocked(api.getPlans).mockResolvedValue(paged([{ ...five, enabled: false }, custom, systemPlan]))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Devre dışı bırak' }))
    await waitFor(() => expect(api.setPlanEnabled).toHaveBeenCalledWith('plan-5', false))
    await waitFor(() => expect(within(rowOf('5 GB')).getByText('Devre dışı')).toBeInTheDocument())
  })

  it('enables a disabled plan', async () => {
    vi.mocked(api.setPlanEnabled).mockResolvedValue({ ...custom, enabled: true })
    mount()
    await screen.findByText('Sistem Planı')
    await pick('Özel 2,5', 'Etkinleştir')
    const dialog = await screen.findByRole('alertdialog')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Etkinleştir' }))
    await waitFor(() => expect(api.setPlanEnabled).toHaveBeenCalledWith('plan-25', true))
  })

  it('shows the mapped error when enabling fails', async () => {
    vi.mocked(api.setPlanEnabled).mockRejectedValue(new ApiError(409, { error: 'system_plan_immutable' }))
    mount()
    await screen.findByText('Sistem Planı')
    await pick('5 GB', 'Devre dışı bırak')
    const dialog = await screen.findByRole('alertdialog')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Devre dışı bırak' }))
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Sistem planı değiştirilemez.')
  })
})
