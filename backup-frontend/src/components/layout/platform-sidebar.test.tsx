import { act, fireEvent, screen, within } from '@testing-library/react'
import { Route, createRoutesFromChildren, matchRoutes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ThemeProvider } from '@/components/theme-provider'
import { renderPlatform } from '@/features/platform/test-utils'
import { changeLanguage } from '@/lib/i18n/runtime'
import { platformRoutes } from '@/route-tables'
import { PlatformShell } from './platform-shell'
import { PlatformSidebar } from './platform-sidebar'

const nav = () => screen.getAllByRole('navigation')[0]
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
    expect(links('Ayarlar')).toEqual([['Bildirim altyapısı', '/platform/notification-transports'], ['Yedekleme bilgisayarı ayarları', '/platform/agent-settings']])
    expect(within(nav()).getByRole('link', { name: 'Çalışma alanı arayüzüne dön' })).toHaveAttribute('href', '/')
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
    expect(links('Settings').map(([label]) => label)).toEqual(['Notification infrastructure', 'Backup computer settings'])
    expect(labels().join(' ')).not.toMatch(/agent\b/i)
  })

  it('never links to a page that has no route', () => {
    renderPlatform(<PlatformSidebar />)
    const routes = createRoutesFromChildren(platformRoutes)
    const targets = within(nav()).getAllByRole('link').map((link) => link.getAttribute('href')!).filter((href) => href.startsWith('/platform'))
    expect(targets).toHaveLength(12)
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
    const showModal = vi.fn(function (this: HTMLDialogElement) { this.setAttribute('open', '') })
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value: showModal })
    renderPlatform(null, { routes: <Route element={<ThemeProvider><PlatformShell /></ThemeProvider>}><Route path="*" element={null} /></Route> })
    fireEvent.click(await screen.findByRole('button', { name: 'Menüyü aç' }))
    const drawer = screen.getByRole('dialog', { name: 'Platform menüsü' })
    expect(showModal).toHaveBeenCalled()
    expect(within(drawer).getByRole('link', { name: 'Denetim kaydı' })).toHaveAttribute('href', '/platform/audit')
    expect(within(drawer).getByRole('button', { name: 'Menüyü kapat' })).toBeInTheDocument()
  })
})
