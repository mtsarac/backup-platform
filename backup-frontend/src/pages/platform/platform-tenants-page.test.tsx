import { beforeEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as api from '@/features/platform/api'
import { paged, renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { makePlan, makeSubscription } from '@/features/platform/plans/test-fixtures'
import type { PlatformTenant } from '@/features/platform/types'
import { ApiError } from '@/lib/api/client'
import { PlatformTenantsPage } from './platform-tenants-page'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'

vi.mock('@/features/platform/api')

const acme: PlatformTenant = { tenantId: 'tenant-a', name: 'Acme A.Ş.', memberCount: 4, agentCount: 2, enrollmentEnabled: true, planId: 'plan-five', planName: 'Beş GB' }
const globex: PlatformTenant = { tenantId: 'tenant-b', name: 'Globex', memberCount: 1, agentCount: 0, enrollmentEnabled: false, planId: null, planName: null }

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getTenants).mockResolvedValue(paged([acme, globex]))
})

async function openRowMenu(row: HTMLElement, item: string) {
  await userEvent.click(within(row).getByRole('button', { name: /İşlemler/ }))
  await userEvent.click(await screen.findByRole('menuitem', { name: item }))
}
describe('platform tenants list', () => {
  it('shows a loading state before rows', async () => {
    vi.mocked(api.getTenants).mockReturnValue(new Promise(() => undefined))
    renderPlatform(<PlatformTenantsPage />)
    expect(await screen.findByRole('status')).toHaveTextContent('Yükleniyor')
  })

  it('renders rows with detail links, enrollment state and Yönet action', async () => {
    renderPlatform(<PlatformTenantsPage />)
    const row = (await screen.findByRole('link', { name: 'Acme A.Ş.' })).closest('tr')!
    expect(screen.getByRole('link', { name: 'Acme A.Ş.' })).toHaveAttribute('href', '/platform/tenants/tenant-a')
    expect(within(row).getByText('4')).toBeInTheDocument()
    expect(within(row).getByText('Kayıt açık')).toBeInTheDocument()
    await openRowMenu(row, 'Yönet')
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/tenants/tenant-a'))
    expect(within(screen.getByRole('link', { name: 'Globex' }).closest('tr')!).getByText('Kayıt kapalı')).toBeInTheDocument()
    await openRowMenu(screen.getByRole('link', { name: 'Globex' }).closest('tr')!, 'Yönet')
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/tenants/tenant-b'))
    expect(api.getTenants).toHaveBeenCalledWith({ page: 1, pageSize: 25 }, expect.any(AbortSignal))
  })

  it('passes the stoppedDeletions server filter from the URL and shows the facet', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme]))
    renderPlatform(<PlatformTenantsPage />, { path: '/platform/tenants?stoppedDeletions=true', route: '/platform/tenants' })
    expect(await screen.findByRole('link', { name: 'Acme A.Ş.' })).toBeVisible()
    expect(screen.queryByRole('link', { name: 'Globex' })).toBeNull()
    expect(screen.getByRole('button', { name: 'Duran silmeler: Var' })).toBeVisible()
    expect(api.getTenants).toHaveBeenCalledWith({ stoppedDeletions: 'true', page: 1, pageSize: 25 }, expect.any(AbortSignal))
  })

  it('shows workspace names, people, computers and enrollment as view-only cards on small screens', async () => {
    setViewport(false)
    renderPlatform(<PlatformTenantsPage />)
    const link = await screen.findByRole('link', { name: 'Acme A.Ş.' })
    const card = within(link.closest('li')!)
    expect(screen.getByRole('list', { name: 'Çalışma alanları' })).toBeInTheDocument()
    expect(card.getByText('Kişiler')).toBeInTheDocument()
    expect(card.getByText('4')).toBeInTheDocument()
    expect(card.getByText('Yedekleme bilgisayarları')).toBeInTheDocument()
    expect(card.getByText('2')).toBeInTheDocument()
    expect(card.getByText('Kayıt açık')).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(card.queryByRole('link', { name: 'Yönet' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni çalışma alanı' })).not.toBeInTheDocument()
  })

  it('offers no create action on small screens, not even with an empty list', async () => {
    setViewport(false)
    vi.mocked(api.getTenants).mockResolvedValue(paged<PlatformTenant>([]))
    renderPlatform(<PlatformTenantsPage />)
    expect(await screen.findByText("Henüz çalışma alanı yok.")).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni çalışma alanı' })).not.toBeInTheDocument()
  })

  it('has no accessibility violations', async () => {
    const { container } = renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    expect(await axeViolations(container)).toEqual([])
  })

  it('paginates through the URL and searches from page one', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme], { totalCount: 60, pageSize: 25 }))
    renderPlatform(<PlatformTenantsPage />, { path: '/platform/tenants?page=2' })
    expect(await screen.findByText('26-50 / 60 kayıt')).toBeInTheDocument()
    expect(api.getTenants).toHaveBeenCalledWith({ page: 2, pageSize: 25 }, expect.any(AbortSignal))
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/tenants?page=3'))
    await screen.findByText('51-60 / 60 kayıt')
    expect(screen.getByRole('button', { name: 'Sonraki' })).toBeDisabled()
    await userEvent.type(screen.getByRole('searchbox', { name: "Çalışma alanı ara" }), 'acme')
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platform/tenants?search=acme'))
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith({ search: 'acme', page: 1, pageSize: 25 }, expect.any(AbortSignal)))
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme], { totalCount: 60, pageSize: 25 }))
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith({ page: 1, pageSize: 50 }, expect.any(AbortSignal)))
  })

  it('sends sortable column changes to the server', async () => {
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    await userEvent.click(screen.getByRole('button', { name: /Kişiler/ }))
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'memberCount', dir: 'asc' }, expect.any(AbortSignal)))
  })

  it('renders an empty state', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged<PlatformTenant>([]))
    renderPlatform(<PlatformTenantsPage />)
    expect(await screen.findByText("Henüz çalışma alanı yok.")).toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: "Çalışma alanı sayfaları" })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Yeni çalışma alanı' }))
    expect(await screen.findByRole('dialog')).toHaveTextContent('Yeni çalışma alanı')
  })

  it('renders a server error as an alert', async () => {
    vi.mocked(api.getTenants).mockRejectedValue(new ApiError(500))
    renderPlatform(<PlatformTenantsPage />)
    expect(await screen.findByText('Sunucu isteği tamamlayamadı. Daha sonra tekrar deneyin.')).toBeInTheDocument()
  })

  it('renders the authorization state for a 403 instead of a generic error', async () => {
    vi.mocked(api.getTenants).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformTenantsPage />)
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Bu alan için yetkiniz yok')
    expect(within(alert).getByRole('link', { name: 'Ana sayfaya dön' })).toHaveAttribute('href', '/')
  })

  it('creates a tenant, refreshes the list and clears the form', async () => {
    vi.mocked(api.createTenant).mockResolvedValue({ tenantId: 'tenant-c', name: 'Initech', memberCount: 0, agentCount: 0, enrollmentEnabled: false, planId: null, planName: null })
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme, globex, { tenantId: 'tenant-c', name: 'Initech', memberCount: 0, agentCount: 0, enrollmentEnabled: false, planId: null, planName: null }]))
    await userEvent.click(screen.getByRole('button', { name: "Yeni çalışma alanı" }))
    await userEvent.type(screen.getByLabelText("Çalışma alanı adı"), '  Initech ')
    await userEvent.click(screen.getByRole('button', { name: "Çalışma alanı oluştur" }))
    expect(await screen.findByRole('link', { name: 'Initech' })).toBeInTheDocument()
    expect(api.createTenant).toHaveBeenCalledWith('Initech')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(screen.getByRole('status')).toHaveTextContent('Initech')
    await userEvent.click(screen.getByRole('button', { name: "Yeni çalışma alanı" }))
    expect(screen.getByLabelText("Çalışma alanı adı")).toHaveValue('')
  })

  it('shows a validation failure for a rejected name', async () => {
    vi.mocked(api.createTenant).mockRejectedValue(new ApiError(400, { error: 'invalid_request', field: 'name' }))
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    await userEvent.click(screen.getByRole('button', { name: "Yeni çalışma alanı" }))
    await userEvent.type(screen.getByLabelText("Çalışma alanı adı"), 'x')
    await userEvent.click(screen.getByRole('button', { name: "Çalışma alanı oluştur" }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Girilen değer geçersiz')
    expect(screen.getByLabelText("Çalışma alanı adı")).toBeInvalid()
  })

  it('says the workspace name is taken when the server refuses a duplicate', async () => {
    vi.mocked(api.createTenant).mockRejectedValue(new ApiError(409, { error: 'tenant_name_taken' }))
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    await userEvent.click(screen.getByRole('button', { name: "Yeni çalışma alanı" }))
    await userEvent.type(screen.getByLabelText("Çalışma alanı adı"), 'Acme A.Ş.')
    await userEvent.click(screen.getByRole('button', { name: "Çalışma alanı oluştur" }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu adla bir çalışma alanı zaten var')
  })

  it('shows each workspace plan and an explicit no-plan state', async () => {
    renderPlatform(<PlatformTenantsPage />)
    const acmeRow = (await screen.findByRole('link', { name: 'Acme A.Ş.' })).closest('tr')!
    expect(within(acmeRow).getByText('Beş GB')).toBeInTheDocument()
    const globexRow = screen.getByRole('link', { name: 'Globex' }).closest('tr')!
    expect(within(globexRow).getByText('Plan yok')).toBeInTheDocument()
  })

  it('reads every row plan from the one paginated workspace response, not a request per row', async () => {
    renderPlatform(<PlatformTenantsPage />)
    await screen.findByRole('link', { name: 'Acme A.Ş.' })
    expect(api.getTenants).toHaveBeenCalledTimes(1)
    expect(api.getTenants).toHaveBeenCalledWith({ page: 1, pageSize: 25 }, expect.any(AbortSignal))
    expect(api.getTenantSubscription).not.toHaveBeenCalled()
    expect(api.getPlans).not.toHaveBeenCalled()
  })

  it('assigns a plan from a row and refreshes that row after the dialog closes', async () => {
    vi.mocked(api.getPlans).mockResolvedValue(paged([makePlan({ planId: 'plan-ten', name: 'Kurumsal 10' })]))
    vi.mocked(api.assignSubscriptionPlan).mockResolvedValue({
      outcome: 'assigned', subscription: makeSubscription({ tenantId: 'tenant-b', planId: 'plan-ten', planName: 'Kurumsal 10' }), previousSubscriptionId: null,
    })
    renderPlatform(<PlatformTenantsPage />)
    const globexRow = (await screen.findByRole('link', { name: 'Globex' })).closest('tr')!
    await openRowMenu(globexRow, 'Plan ata')
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    fireEvent.click(await screen.findByRole('option', { name: /Kurumsal 10/ }))
    vi.mocked(api.getTenants).mockResolvedValue(paged([acme, { ...globex, planId: 'plan-ten', planName: 'Kurumsal 10' }]))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Plan ata' }))
    await waitFor(() => expect(api.assignSubscriptionPlan).toHaveBeenCalledWith('tenant-b', { planId: 'plan-ten' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    const updated = (await screen.findByRole('link', { name: 'Globex' })).closest('tr')!
    expect(await within(updated).findByText('Kurumsal 10')).toBeInTheDocument()
  })

  it('changes a plan from a row and keeps the current plan out of the picker', async () => {
    vi.mocked(api.getPlans).mockResolvedValue(paged([makePlan({ planId: 'plan-five', name: 'Beş GB' }), makePlan({ planId: 'plan-ten', name: 'Kurumsal 10' })]))
    renderPlatform(<PlatformTenantsPage />)
    const acmeRow = (await screen.findByRole('link', { name: 'Acme A.Ş.' })).closest('tr')!
    await openRowMenu(acmeRow, 'Planı değiştir')
    const dialog = await screen.findByRole('dialog')
    expect(dialog).toHaveTextContent('Beş GB')
    fireEvent.click(within(dialog).getByRole('combobox', { name: 'Plan' }))
    expect(await screen.findByRole('option', { name: /Kurumsal 10/ })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: /Beş GB/ })).not.toBeInTheDocument()
  })

  it('offers no plan action to a non-platform-admin', async () => {
    renderPlatform(<PlatformTenantsPage />, { user: tenantOwner })
    const row = (await screen.findByRole('link', { name: 'Acme A.Ş.' })).closest('tr')!
    await userEvent.click(within(row).getByRole('button', { name: /İşlemler/ }))
    expect(await screen.findByRole('menuitem', { name: 'Yönet' })).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Plan ata' })).not.toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Planı değiştir' })).not.toBeInTheDocument()
  })
})

it('shows no breadcrumb on the list page', async () => {
  renderPlatform(<PlatformTenantsPage />)
  await screen.findByRole('link', { name: 'Acme A.Ş.' })
  expect(screen.queryByRole('navigation', { name: 'Sayfa yolu' })).not.toBeInTheDocument()
})
