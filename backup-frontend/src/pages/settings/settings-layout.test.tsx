import { screen, within } from '@testing-library/react'
import { axeViolations } from '@/test/axe'
import { render } from '@/test/render'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { describe, expect, it, vi } from 'vitest'
import { SettingsLayout } from './settings-layout'

const auth = vi.hoisted(() => ({ role: 'UserAdmin' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' } }) }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: auth.role } }) }))

function mount(path: string) {
  render(<MemoryRouter initialEntries={[path]}><Routes>
    <Route path="/tenants/:tenantId/settings" element={<SettingsLayout />}>
      <Route index element={<p>profile section</p>} />
      <Route path="security" element={<p>security section</p>} />
      <Route path="notifications" element={<p>workspace notifications section</p>} />
    </Route>
  </Routes></MemoryRouter>)
  return screen.getByRole('navigation', { name: 'Ayar bölümleri' })
}

describe('Settings layout', () => {
  it('shows grouped left navigation with personal and workspace sections, the open one marked current', async () => {
    auth.role = 'UserAdmin'
    const nav = mount('/tenants/tenant-a/settings/notifications')
    expect(screen.getByRole('heading', { level: 1, name: 'Ayarlar' })).toBeInTheDocument()
    expect(within(nav).getByText('Kişisel')).toBeInTheDocument()
    expect(within(nav).getByText('Çalışma alanı')).toBeInTheDocument()
    expect(within(nav).getAllByRole('link').map((link) => [link.textContent, link.getAttribute('href')])).toEqual([
      ['Profil', '/tenants/tenant-a/settings/profile'],
      ['Güvenlik', '/tenants/tenant-a/settings/security'],
      ['Oturumlarım', '/tenants/tenant-a/settings/sessions'],
      ['Bildirim tercihlerim', '/tenants/tenant-a/settings/personal-notifications'],
      ['Genel', '/tenants/tenant-a/settings/general'],
      ['Üyeler', '/tenants/tenant-a/settings/members'],
      ['Bildirimler', '/tenants/tenant-a/settings/notifications'],
      ['Gönderim geçmişi', '/tenants/tenant-a/settings/deliveries'],
      ['Kurtarma anahtarı', '/tenants/tenant-a/settings/recovery-key'],
      ['Yükleme hızı sınırı', '/tenants/tenant-a/settings/bandwidth'],
    ])
    expect(within(nav).getByRole('link', { current: 'page' })).toHaveTextContent('Bildirimler')
    expect(screen.getByText('workspace notifications section')).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows the platform group only for a platform admin', async () => {
    auth.role = 'PlatformAdmin'
    const nav = mount('/tenants/tenant-a/settings/security')
    expect(within(nav).getByText('Platform')).toBeInTheDocument()
    expect(within(nav).getByRole('link', { name: 'Saklama süresi' })).toHaveAttribute('href', '/tenants/tenant-a/settings/retention')
    expect(await axeViolations(document.body)).toEqual([])
  })
})
