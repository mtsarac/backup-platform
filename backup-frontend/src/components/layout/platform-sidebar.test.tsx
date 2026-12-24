import { act, fireEvent, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route, createRoutesFromChildren, matchRoutes, useNavigate } from 'react-router-dom'
import { beforeEach, describe, expect, it } from 'vitest'
import { ThemeProvider } from '@/components/theme-provider'
import { platformAdmin, renderPlatform } from '@/features/platform/test-utils'
import { changeLanguage } from '@/lib/i18n/runtime'
import { platformRoutes } from '@/route-tables'
import { PlatformShell } from './platform-shell'
import { PlatformSidebar } from './platform-sidebar'

const nav = () => screen.getAllByRole('navigation')[0]!
const group = (name: string) => within(nav()).getByRole('group', { name })
const links = (name: string) => within(group(name)).getAllByRole('link').map((link) => [link.textContent, link.getAttribute('href')])

beforeEach(() => { localStorage.setItem('backup-theme', 'light') })

describe('Platform sidebar', () => {
  it('groups every platform page under plain-language headings with unchanged URLs', () => {
    renderPlatform(<PlatformSidebar />)
    expect(links('Genel bakış')).toEqual([['Platform özeti', '/platform']])
    expect(within(nav().closest('aside')!).getByText('Platform yöneticisi')).toBeInTheDocument()
    expect(links('Müşteriler')).toEqual([
      ['Çalışma alanları', '/platform/tenants'],
      ['Kullanıcılar', '/platform/users'],
      ['Planlar', '/platform/plans'],
      ['Demo talepleri', '/platform/demo-requests'],
    ])
    expect(links('Altyapı')).toEqual([
      ['Yedekleme bilgisayarları', '/platform/agents'],
      ['Depolama', '/platform/storage'],
      ['Kota politikaları', '/platform/quota-policies'],
    ])
    expect(links('Güvenlik ve destek')).toEqual([
      ['Denetim kaydı', '/platform/audit'],
      ['Paylaşılan yedekler', '/platform/shares'],
    ])
    expect(links('Ayarlar')).toEqual([['Platform ayarları', '/platform/notification-transports']])
    expect(within(nav()).getByRole('link', { name: 'Çalışma alanı arayüzüne dön' })).toHaveAttribute('href', '/')
  })

  it.each(['/platform/notification-transports', '/platform/agent-settings'])('marks the settings entry current on %s', (path) => {
    renderPlatform(<PlatformSidebar />, { path })
    expect(within(group('Ayarlar')).getByRole('link')).toHaveAttribute('aria-current', 'page')
  })

  it('uses plain words in either language', () => {
    renderPlatform(<PlatformSidebar />)
    const labels = () => within(nav()).getAllByRole('link').map((link) => link.textContent ?? '')
    expect(labels().join(' ')).not.toMatch(/ajan|tenant|audit/i)
    act(() => changeLanguage('en'))
    expect(links('Overview').map(([label]) => label)).toEqual(['Platform overview'])
    expect(links('Customers').map(([label]) => label)).toEqual(['Workspaces', 'Users', 'Plans', 'Demo requests'])
    expect(links('Infrastructure').map(([label]) => label)).toEqual(['Backup computers', 'Storage', 'Quota policies'])
    expect(links('Security and support').map(([label]) => label)).toEqual(['Audit log', 'Shared backups'])
    expect(links('Settings').map(([label]) => label)).toEqual(['Platform settings'])
    expect(labels().join(' ')).not.toMatch(/agent\b/i)
  })

  it('never links to a page that has no route', () => {
    renderPlatform(<PlatformSidebar />)
    const routes = createRoutesFromChildren(platformRoutes)
    const targets = within(nav()).getAllByRole('link').map((link) => link.getAttribute('href')!).filter((href) => href.startsWith('/platform'))
    expect(targets).toHaveLength(11)
    const removedRoute = `/${['break', 'glass'].join('-')}`
    expect(matchRoutes(routes, removedRoute)?.at(-1)?.route.path).toBe('*')
    expect(matchRoutes(routes, `${removedRoute}/request-a`)?.at(-1)?.route.path).toBe('*')
    for (const href of targets) expect(matchRoutes(routes, href.slice('/platform'.length) || '/')?.at(-1)?.route.path, href).not.toBe('*')
  })

  it('pins the account settings entry with the display name', () => {
    renderPlatform(<PlatformSidebar />)
    const entry = within(nav().closest('aside')!).getByRole('link', { name: /Platform Operatörü/ })
    expect(entry).toHaveAttribute('href', '/account')
    expect(entry).toHaveTextContent('Ayarlar')
  })

  it('opens the same menu in a drawer from the top bar on phones', async () => {
    renderPlatform(null, { routes: <Route element={<ThemeProvider><PlatformShell /></ThemeProvider>}><Route path="*" element={null} /></Route> })
    fireEvent.click(await screen.findByRole('button', { name: 'Menüyü aç' }))
    const drawer = screen.getByRole('dialog', { name: 'Platform menüsü' })
    expect(within(drawer).getByRole('link', { name: 'Denetim kaydı' })).toHaveAttribute('href', '/platform/audit')
    expect(within(drawer).getByRole('button', { name: 'Menüyü kapat' })).toBeInTheDocument()
  })
})

function BackButton() {
  const navigate = useNavigate()
  return <button type="button" onClick={() => navigate(-1)}>Geri</button>
}

describe('Workspace switch', () => {
  it('targets the first workspace home and keeps its label on one line', () => {
    renderPlatform(<PlatformSidebar />, { tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })
    const link = within(nav()).getByRole('link', { name: 'Çalışma alanı arayüzüne dön' })
    expect(link).toHaveAttribute('href', '/tenants/tenant-a')
    expect(within(link).getByText('Çalışma alanı arayüzüne dön')).toHaveClass('truncate')
  })

  it('returns to the workspace home and back to platform administration', async () => {
    const user = userEvent.setup()
    const tenants = [{ tenantId: 'tenant-a', name: 'Acme' } as never]
    renderPlatform(null, {
      path: '/platform', user: platformAdmin, tenants,
      routes: <>
        <Route path="/platform" element={<><h1>Platform özeti</h1><PlatformSidebar /></>} />
        <Route path="/tenants/:tenantId" element={<><h1>Çalışma alanı ana sayfası</h1><BackButton /></>} />
      </>,
    })
    await user.click(within(nav()).getByRole('link', { name: 'Çalışma alanı arayüzüne dön' }))
    expect(screen.getByRole('heading', { name: 'Çalışma alanı ana sayfası' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Geri' }))
    expect(await screen.findByRole('heading', { name: 'Platform özeti' })).toBeInTheDocument()
  })
})
