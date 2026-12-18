import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as api from '@/features/platform/api'
import { paged, renderPlatform } from '@/features/platform/test-utils'
import type { PlatformUser } from '@/features/platform/types'
import { ApiError } from '@/lib/api/client'
import { PlatformUsersPage } from './platform-users-page'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { actionName } from '@/lib/accessible-name'

vi.mock('@/features/platform/api')

const admin: PlatformUser = { userId: 'u1', displayName: 'Root Admin', username: 'root', email: 'root@example.com', role: 'PlatformAdmin', membershipCount: 0, isDisabled: false, isManuallyDisabled: false, isSecurityDisabled: false, isNoMembershipDisabled: false, manualDisableReason: null, deletionRequestedAt: null }
const member: PlatformUser = { userId: 'u2', displayName: 'Ayşe Yılmaz', username: 'ayse', email: 'ayse@example.com', role: 'UserAdmin', membershipCount: 3, isDisabled: false, isManuallyDisabled: false, isSecurityDisabled: false, isNoMembershipDisabled: false, manualDisableReason: null, deletionRequestedAt: null }
const tenants = [{ tenantId: 't1', name: 'Acme', memberCount: 1, agentCount: 0, enrollmentEnabled: true, planId: null, planName: null }, { tenantId: 't2', name: 'Beta', memberCount: 0, agentCount: 0, enrollmentEnabled: true, planId: null, planName: null }]

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getUsers).mockResolvedValue(paged([admin, member]))
  vi.mocked(api.getTenants).mockResolvedValue(paged(tenants))
})

async function openActions(name: string) {
  await userEvent.click(await screen.findByRole('button', { name: actionName('İşlemler', name) }))
}

const roleLabels: Record<string, string> = { PlatformAdmin: 'Platform yöneticisi' }

async function chooseRole(role: string) {
  await userEvent.click(screen.getByRole('combobox', { name: 'Rol' }))
  await userEvent.click(await screen.findByRole('option', { name: roleLabels[role] }))
}

async function createForm() {
  await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
  await userEvent.type(screen.getByLabelText('Kullanıcı adı'), 'deniz')
  await userEvent.type(screen.getByLabelText('E-posta'), 'deniz@example.com')
  await userEvent.type(screen.getByLabelText('Görünen ad'), 'Deniz Kaya')
  await userEvent.type(screen.getByLabelText('Şifre'), 'secret-password')
}

async function pickWorkspace(name: string) {
  await userEvent.click(screen.getByRole('combobox', { name: 'Çalışma alanı' }))
  await userEvent.click(await screen.findByRole('option', { name }))
}

describe('platform users', () => {
  it('sends searches and sort changes to the server and resets the page', async () => {
    renderPlatform(<PlatformUsersPage />, { path: '/platform/users?page=2' })
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Kullanıcı ara' }), 'ayse')
    await waitFor(() => expect(api.getUsers).toHaveBeenLastCalledWith({ search: 'ayse', page: 1, pageSize: 25 }, expect.any(AbortSignal)))
    await userEvent.click(screen.getByRole('button', { name: /E-posta/ }))
    await waitFor(() => expect(api.getUsers).toHaveBeenLastCalledWith({ search: 'ayse', page: 1, pageSize: 25, sort: 'email', dir: 'asc' }, expect.any(AbortSignal)))
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
    await waitFor(() => expect(api.getUsers).toHaveBeenLastCalledWith({ page: 1, pageSize: 50 }, expect.any(AbortSignal)))
  })

  it('keeps every row action in one menu and keeps the warnings', async () => {
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Ayşe Yılmaz')
    await openActions('Ayşe Yılmaz')
    expect(await screen.findByRole('menuitem', { name: 'Düzenle' })).toBeVisible()
    expect(await screen.findByRole('menuitem', { name: 'Devre dışı bırak' })).toBeVisible()
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Geçici şifre ata' }))
    expect(screen.getByText(/tüm açık oturumları sonlandırılır/)).toBeInTheDocument()
  })

  it('lists account details and opens the create action with an empty list', async () => {
    vi.mocked(api.getUsers).mockResolvedValueOnce(paged([]))
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Henüz kullanıcı yok.')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
    expect(screen.getByRole('dialog')).toHaveTextContent('Yeni kullanıcı')
  })

  it('requires one workspace for UserAdmin from the searchable picker', async () => {
    vi.mocked(api.createUser).mockResolvedValue(member)
    renderPlatform(<PlatformUsersPage />)
    expect(await screen.findByText('ayse@example.com')).toBeInTheDocument()
    await createForm()
    const submit = screen.getByRole('button', { name: 'Kullanıcı oluştur' })
    expect(submit).toBeDisabled()
    await pickWorkspace('Acme')
    await userEvent.click(submit)
    expect(api.createUser).toHaveBeenCalledWith({ username: 'deniz', email: 'deniz@example.com', displayName: 'Deniz Kaya', password: 'secret-password', role: 'UserAdmin', tenantIds: ['t1'] })
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
  })

  it('creates a user without an email and says email recovery is unavailable', async () => {
    vi.mocked(api.createUser).mockResolvedValue(member)
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Root Admin')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
    expect(screen.getByText(/E-posta yoksa parola sıfırlama kullanılamaz/)).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('Kullanıcı adı'), 'deniz')
    await userEvent.type(screen.getByLabelText('Görünen ad'), 'Deniz Kaya')
    await userEvent.type(screen.getByLabelText('Şifre'), 'x')
    await pickWorkspace('Beta')
    await userEvent.click(screen.getByRole('button', { name: 'Kullanıcı oluştur' }))
    expect(api.createUser).toHaveBeenCalledWith(expect.objectContaining({ email: '', password: 'x', tenantIds: ['t2'] }))
  })

  it('links to workspace creation when no workspace exists', async () => {
    vi.mocked(api.getTenants).mockResolvedValue(paged([]))
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Root Admin')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
    const link = await screen.findByRole('link', { name: 'Çalışma alanı oluşturun' })
    expect(link).toHaveAttribute('href', '/platform/tenants')
  })

  it('searches workspaces on the server from the picker', async () => {
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('ayse@example.com')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
    await userEvent.type(await screen.findByRole('combobox', { name: 'Çalışma alanı' }), 'Bet')
    await waitFor(() => expect(api.getTenants).toHaveBeenLastCalledWith(expect.objectContaining({ search: 'Bet', page: 1, pageSize: 25 }), expect.any(AbortSignal)))
    await userEvent.click(await screen.findByRole('option', { name: 'Beta' }))
    expect(screen.getByRole('combobox', { name: 'Çalışma alanı' })).toHaveValue('Beta')
  })

  it('creates PlatformAdmin without memberships after changing roles', async () => {
    vi.mocked(api.createUser).mockResolvedValue(admin)
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Root Admin')
    await createForm()
    await pickWorkspace('Acme')
    await chooseRole('PlatformAdmin')
    expect(screen.queryByRole('combobox', { name: 'Çalışma alanı' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Kullanıcı oluştur' }))
    expect(api.createUser).toHaveBeenCalledWith(expect.objectContaining({ role: 'PlatformAdmin', tenantIds: [] }))
  })

  it('edits an existing account and refreshes the list', async () => {
    vi.mocked(api.updateUser).mockResolvedValue({ ...member, displayName: 'Ayşe Yeni' })
    renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    const dialog = screen.getByRole('dialog')
    await userEvent.clear(within(dialog).getByLabelText('Görünen ad'))
    await userEvent.type(within(dialog).getByLabelText('Görünen ad'), 'Ayşe Yeni')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    expect(api.updateUser).toHaveBeenCalledWith('u2', { displayName: 'Ayşe Yeni', username: 'ayse', email: 'ayse@example.com', role: 'UserAdmin' })
    await waitFor(() => expect(api.getUsers).toHaveBeenCalledTimes(2))
  })

  it('shows API validation errors without displaying the password', async () => {
    vi.mocked(api.createUser).mockRejectedValue(new ApiError(409, { error: 'identity_taken' }))
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Root Admin')
    await createForm()
    await pickWorkspace('Acme')
    await userEvent.click(screen.getByRole('button', { name: 'Kullanıcı oluştur' }))
    expect(await screen.findByText('Kullanıcı adı veya e-posta zaten kullanılıyor.')).toBeInTheDocument()
    expect(screen.getByRole('dialog')).not.toHaveTextContent('secret-password')
  })

  it('marks the field rejected by account validation and permits a retry', async () => {
    vi.mocked(api.createUser).mockRejectedValueOnce(new ApiError(400, { error: 'invalid_request', field: 'username', code: 'invalid_value' })).mockResolvedValueOnce(member)
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Root Admin')
    await createForm()
    await pickWorkspace('Acme')
    await userEvent.click(screen.getByRole('button', { name: 'Kullanıcı oluştur' }))
    await waitFor(() => expect(screen.getByLabelText('Kullanıcı adı')).toHaveAttribute('aria-invalid', 'true'))
    expect(screen.getByText('Girilen değer geçersiz.')).toBeInTheDocument()
    expect(screen.getByRole('dialog')).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('Şifre'), 'secret-password')
    await userEvent.click(screen.getByRole('button', { name: 'Kullanıcı oluştur' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(api.createUser).toHaveBeenCalledTimes(2)
  })

  it('allows editing accounts without a password credential', async () => {
    vi.mocked(api.getUsers).mockResolvedValue(paged([{ ...member, username: null, email: null }]))
    renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    expect(screen.getByLabelText('Kullanıcı adı')).toHaveValue('')
    expect(screen.getByLabelText('E-posta')).toHaveValue('')
  })

  it('shows update errors and keeps the dialog open', async () => {
    vi.mocked(api.updateUser).mockRejectedValue(new ApiError(400, { error: 'platform_admin_membership_not_allowed' }))
    renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    await chooseRole('PlatformAdmin')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByText('Platform yöneticisinin çalışma alanı üyeliği olamaz.')).toBeInTheDocument()
    expect(screen.getByRole('dialog')).toBeInTheDocument()
  })

  it('disables a user only after confirmation and sends the reason', async () => {
    vi.mocked(api.disableUser).mockResolvedValue(member)
    renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Devre dışı bırak' }))
    const dialog = within(await screen.findByRole('alertdialog'))
    expect(api.disableUser).not.toHaveBeenCalled()
    await userEvent.type(dialog.getByLabelText('Devre dışı bırakma nedeni'), 'ayrıldı')
    await userEvent.click(dialog.getByRole('button', { name: 'Devre dışı bırak' }))
    await waitFor(() => expect(api.disableUser).toHaveBeenCalledWith('u2', 'ayrıldı'))
  })

  it('keeps the confirmation dialog open and renders an alert when disabling the last platform admin fails', async () => {
    vi.mocked(api.disableUser).mockRejectedValue(new ApiError(409, { error: 'last_platform_admin' }))
    renderPlatform(<PlatformUsersPage />)
    await openActions('Root Admin')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Devre dışı bırak' }))
    const dialog = await screen.findByRole('alertdialog')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Devre dışı bırak' }))
    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveTextContent('Son Platform Yöneticisi')
    expect(screen.getByRole('alertdialog')).toBe(dialog)
  })

  it('enables a manually disabled user and renders an error alert when enabling fails', async () => {
    vi.mocked(api.getUsers).mockResolvedValue(paged([{ ...member, isDisabled: true, isManuallyDisabled: true }]))
    vi.mocked(api.enableUser).mockResolvedValueOnce(member)
    const first = renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Etkinleştir' }))
    await waitFor(() => expect(api.enableUser).toHaveBeenCalledWith('u2'))
    expect(await screen.findByRole('status')).toHaveTextContent('“Ayşe Yılmaz” kullanıcısı etkinleştirildi.')
    first.unmount()

    vi.mocked(api.enableUser).mockRejectedValueOnce(new ApiError(500))
    renderPlatform(<PlatformUsersPage />)
    await openActions('Ayşe Yılmaz')
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Etkinleştir' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Sunucu isteği tamamlayamadı')
  })

  it('shows rows without any mutation on small screens', async () => {
    setViewport(false)
    renderPlatform(<PlatformUsersPage />)
    expect(await screen.findByText('Ayşe Yılmaz')).toBeInTheDocument()
    expect(screen.getByText('Root Admin')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni kullanıcı' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
  })

  it('offers no create action on small screens with an empty list', async () => {
    setViewport(false)
    vi.mocked(api.getUsers).mockResolvedValue(paged([]))
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Henüz kullanıcı yok.')
    expect(screen.queryByRole('button', { name: 'Yeni kullanıcı' })).not.toBeInTheDocument()
  })

  it('has no accessibility violations with the create dialog open', async () => {
    const { container } = renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.click(screen.getByRole('button', { name: 'Yeni kullanıcı' }))
    await screen.findByRole('combobox', { name: 'Çalışma alanı' })
    expect(await axeViolations(container)).toEqual([])
  })

  it('has no accessibility violations', async () => {
    const { container } = renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Ayşe Yılmaz')
    expect(await axeViolations(container)).toEqual([])
  })

  it('renders the authorization state for 403', async () => {
    vi.mocked(api.getUsers).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformUsersPage />)
    expect(await screen.findByText('Bu alan için yetkiniz yok')).toBeInTheDocument()
  })

  it('keeps the toolbar and pager when a search matches no user', async () => {
    vi.mocked(api.getUsers).mockImplementation(async query => query.search ? paged([]) : paged([admin, member]))
    renderPlatform(<PlatformUsersPage />)
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Kullanıcı ara' }), 'zzz')
    expect(await screen.findByText('Aramaya uygun kullanıcı bulunamadı.')).toBeInTheDocument()
    expect(screen.getByRole('searchbox', { name: 'Kullanıcı ara' })).toHaveValue('zzz')
    expect(screen.getByRole('button', { name: 'Sütunlar' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByText('Ayşe Yılmaz')).toBeInTheDocument()
  })
})
