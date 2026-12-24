import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, within } from '@testing-library/react'
import { Route } from 'react-router-dom'
import { PlatformAdminRoute } from '@/components/auth/platform-admin-route'
import { PlatformShell } from '@/components/layout/platform-shell'
import { Sidebar } from '@/components/layout/sidebar'
import { ThemeProvider } from '@/components/theme-provider'
import { TenantLandingPage } from '@/pages/tenancy/tenant-landing-page'
import { PlatformDashboardPage } from '@/pages/platform/platform-dashboard-page'
import * as api from './api'
import * as storageApi from './storage/api'
import { usagePage, platformAdmin, renderPlatform, tenantOwner } from './test-utils'

vi.mock('./api')
vi.mock('./storage/api')
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' } }) }))

const tree = <Route path="/platform" element={<PlatformAdminRoute />}>
  <Route element={<ThemeProvider><PlatformShell /></ThemeProvider>}><Route index element={<PlatformDashboardPage />} /></Route>
</Route>

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.setItem('backup-theme', 'light')
  vi.mocked(api.getSummary).mockResolvedValue({ tenants: 3, users: 7, agents: { total: 10, online: 6, offline: 2, unknown: 1, disabled: 1, revoked: 0 }, enabledBackupJobs: 9, failedRunsLast24Hours: 2 })
  vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([]))
})

describe('Platform Administration entry points', () => {
  it('tenant sidebar shows the Platform Administration link to a PlatformAdmin', () => {
    renderPlatform(<Sidebar />, { user: platformAdmin })
    for (const link of screen.getAllByText(/Platform Administration|Platform yönetimi/)) expect(link.closest('a')).toHaveAttribute('href', '/platform')
  })

  it('tenant sidebar hides it from a user who is only a tenant user', () => {
    renderPlatform(<Sidebar />, { user: tenantOwner })
    expect(screen.queryByText(/Platform Administration|Platform yönetimi/)).not.toBeInTheDocument()
    expect(screen.getAllByText(/Yedeklemeler/).length).toBeGreaterThan(0)
  })

  it('sends a PlatformAdmin to platform management even when memberships exist', async () => {
    const tenants = [{ tenantId: 't1', name: 'Bir' }]
    const routes = <><Route path="/" element={<TenantLandingPage />} /><Route path="/platform" element={<p>Platform home</p>} /><Route path="/tenants/:id" element={<p>Tenant home</p>} /></>
    renderPlatform(null, { path: '/', routes, user: platformAdmin, tenants })
    expect(await screen.findByText('Platform home')).toBeInTheDocument()
  })

  it('sends a UserAdmin straight to their tenant without a picker', async () => {
    const routes = <><Route path="/" element={<TenantLandingPage />} /><Route path="/platform" element={<p>Platform home</p>} /><Route path="/tenants/:id" element={<p>Tenant home</p>} /></>
    renderPlatform(null, { path: '/', routes, user: tenantOwner, tenants: [{ tenantId: 't1', name: 'Bir' }] })
    expect(await screen.findByText('Tenant home')).toBeInTheDocument()
    expect(screen.queryByText('Platform home')).not.toBeInTheDocument()
  })

  it('shows a no-workspace state with sign out for a UserAdmin without a tenant', () => {
    renderPlatform(<TenantLandingPage />, { path: '/', route: '/', user: tenantOwner, tenants: [] })
    expect(screen.getByText('Henüz bir çalışma alanı üyeliğiniz yok')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Çıkış' })).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Bir' })).not.toBeInTheDocument()
  })
})

describe('PlatformAdminRoute guard', () => {
  it('renders the authorization state for a non-PlatformAdmin and never calls platform endpoints', async () => {
    renderPlatform(null, { routes: tree, user: tenantOwner })
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Bu alan için yetkiniz yok')
    expect(alert).toHaveTextContent('Bu alan yalnızca platform yöneticileri içindir.')
    expect(alert).not.toHaveTextContent(/Yöneticinize danışın|Çalışma alanı yöneticiliği/)
    expect(within(alert).getByRole('link', { name: 'Ana sayfaya dön' })).toHaveAttribute('href', '/')
    expect(screen.queryByRole('navigation', { name: "Platform gezinme menüsü" })).not.toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Platform özeti' })).not.toBeInTheDocument()
    for (const fn of Object.values(api)) if (typeof fn === 'function') expect(fn).not.toHaveBeenCalled()
    expect(storageApi.getStorageUsage).not.toHaveBeenCalled()
  })

  it('renders the platform shell and dashboard for a PlatformAdmin without tenant selector', async () => {
    renderPlatform(null, { routes: tree, user: platformAdmin })
    expect(await screen.findByRole('heading', { name: 'Platform özeti' })).toBeInTheDocument()
    const nav = screen.getAllByRole('navigation', { name: "Platform gezinme menüsü" })[0]!
    for (const name of ['Platform özeti', 'Çalışma alanları', 'Kullanıcılar', 'Yedekleme bilgisayarları', 'Denetim kaydı']) expect(within(nav).getByRole('link', { name })).toBeInTheDocument()
    expect(within(nav).getByRole('link', { name: "Depolama" })).toHaveAttribute('href', '/platform/storage')
    expect(within(nav).getByRole('link', { name: "Çalışma alanı arayüzüne dön" })).toHaveAttribute('href', '/')
    expect(screen.getAllByText("Platform yönetimi").length).toBeGreaterThan(0)
    expect(within(nav.closest('aside')!).getByText("Platform yöneticisi")).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Platform Operatörü/ })).toHaveAttribute('href', '/account')
    expect(screen.getByRole('button', { name: /^Tema: / })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Çıkış' })).toBeInTheDocument()
    expect(screen.queryByLabelText("Çalışma alanı")).not.toBeInTheDocument()
    expect(api.getSummary).toHaveBeenCalled()
  })
})

describe('platform dashboard', () => {
  it('leads with health, then shows the overview counts and a bounded storage preview with no collapsed block and no repeated counts', async () => {
    renderPlatform(<PlatformDashboardPage />)
    const card = (label: string | RegExp) => screen.getByText(label).parentElement!.parentElement!
    const attention = await screen.findByRole('list', { name: 'Dikkat gerektirenler' })
    expect(document.querySelector('details')).toBeNull()
    expect(within(attention).getAllByRole('link').map(link => link.getAttribute('href'))).toEqual([
      '/platform/audit', '/platform/agents?connectivity=offline', '/platform/agents?connectivity=unknown', '/platform/agents?status=Disabled',
    ])
    expect(card('Çalışma alanları')).toHaveTextContent('3')
    expect(card('Kullanıcılar')).toHaveTextContent('7')
    expect(card('Etkin yedekleme işleri')).toHaveTextContent('9')
    expect(card('Yedekleme bilgisayarları')).toHaveTextContent('10')
    expect(card('Yedekleme bilgisayarları')).toHaveTextContent('6 çevrimiçi · 0 iptal edilmiş')
    expect(screen.queryByText('Başarısız yedeklemeler · son 24 saat')).not.toBeInTheDocument()
    expect(screen.queryByText('Çevrimdışı')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('tab', { name: 'Kapasite' }))
    expect(await screen.findByText('Henüz depolama kullanım kaydı yok.')).toBeVisible()
    expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ page: 1, pageSize: 3 }, expect.any(AbortSignal))
    expect(screen.getByRole('link', { name: 'Tüm depolama kullanımı' })).toHaveAttribute('href', '/platform/storage')
  })
})
