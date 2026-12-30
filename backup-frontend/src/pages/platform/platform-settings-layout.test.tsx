import { screen, within } from '@testing-library/react'
import { Route } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import { PlatformAdminRoute } from '@/components/auth/platform-admin-route'
import { platformAdmin, renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { PlatformSettingsLayout } from './platform-settings-layout'

const tree = <Route path="/platform" element={<PlatformAdminRoute />}>
  <Route element={<PlatformSettingsLayout />}>
    <Route path="agent-settings" element={<p>agent settings section</p>} />
    <Route path="notification-transports" element={<p>transports section</p>} />
  </Route>
</Route>

function mount(path: string, user = platformAdmin) {
  renderPlatform(null, { path, routes: tree, user })
  return screen.getByRole('navigation', { name: 'Platform ayar bölümleri' })
}

describe('Platform settings layout', () => {
  it('groups both platform settings pages in the left navigation', () => {
    const nav = mount('/platform/agent-settings')
    expect(screen.getByRole('heading', { level: 1, name: 'Platform ayarları' })).toBeInTheDocument()
    expect(within(nav).getByText('Ayarlar')).toBeInTheDocument()
    expect(within(nav).getAllByRole('link').map((link) => [link.textContent, link.getAttribute('href')])).toEqual([
      ['Bildirimler', '/platform/notification-transports'],
      ['Başarısız gönderimler', '/platform/failed-deliveries'],
      ['Bilgisayar ayarları', '/platform/agent-settings'],
      ['Kurtarma dosyası', '/platform/recovery-file'],
    ])
  })

  it('opens the section a direct link points at and marks it current', () => {
    const nav = mount('/platform/notification-transports')
    expect(within(nav).getByRole('link', { current: 'page' })).toHaveTextContent('Bildirimler')
    expect(screen.getByText('transports section')).toBeInTheDocument()
  })

  it('denies a workspace admin the settings pages by direct URL', async () => {
    renderPlatform(null, { path: '/platform/agent-settings', routes: tree, user: tenantOwner })
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Bu alan yalnızca platform yöneticileri içindir.')
    expect(screen.queryByRole('navigation', { name: 'Platform ayar bölümleri' })).not.toBeInTheDocument()
    expect(screen.queryByText('agent settings section')).not.toBeInTheDocument()
  })
})
