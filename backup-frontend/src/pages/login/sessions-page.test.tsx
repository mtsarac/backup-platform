import { screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import * as client from '@/lib/api/client'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { AuthContext } from '@/features/auth/auth-context'
import { SessionsPage } from './sessions-page'
import { LoginPage } from './login-page'

import { setViewportWidth } from '@/test/viewport'
const api = vi.hoisted(() => vi.fn())
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof client>(), apiRequest: api }))
const clearAuth = vi.fn(async () => {})
const login = vi.fn(async () => {})
const auth = { user: null, tenants: [], isAuthenticated: false, isLoading: false, error: null, sessionExpired: false, login, completeSecondFactor: vi.fn(), logout: vi.fn(), clearAuth, refresh: vi.fn() }
const FF = 'Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0'
const CH = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/129.0 Safari/537.36'
const IOS = 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1'
const records = [
  { id: 'current', device: FF, ipAddress: '127.0.0.1', lastActivityAt: '2026-01-01T12:00:00Z', isCurrent: true },
  { id: 'other', device: CH, ipAddress: '192.0.2.1', lastActivityAt: '2026-01-02T12:00:00Z', isCurrent: false },
]
function mount(ui: ReactNode) {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={cache}><AuthContext.Provider value={auth}><MemoryRouter>{ui}</MemoryRouter></AuthContext.Provider></QueryClientProvider>)
}
async function rowAction(device: string, action: string) {
  const row = screen.getByText(device).closest('tr')!
  await userEvent.click(within(row).getByRole('button', { name: /İşlemler/ }))
  await userEvent.click(await screen.findByRole('menuitem', { name: action }))
}
beforeEach(() => { vi.clearAllMocks(); api.mockImplementation(async (_path, options) => options?.method === 'DELETE' ? undefined : records) })
afterEach(() => vi.restoreAllMocks())

describe('session management', () => {
  it('has no axe violations', async () => {
    const { container } = mount(<SessionsPage />)
    await screen.findByText(/Firefox · Linux/)
    expect(await axeViolations(container)).toEqual([])
  })

  it('filters sessions between the current session and other sessions', async () => {
    mount(<SessionsPage />)
    await screen.findByText(/Firefox · Linux/)
    await userEvent.click(screen.getAllByRole('button', { name: /^Oturum/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: 'Bu oturum' }))
    expect(screen.getByText(/Firefox · Linux/)).toBeInTheDocument()
    expect(screen.queryByText('Chrome · Windows')).toBeNull()
    await userEvent.click(screen.getAllByRole('button', { name: /^Oturum/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: 'Diğer oturumlar' }))
    expect(screen.getByText('Chrome · Windows')).toBeInTheDocument()
    expect(screen.queryByText(/Firefox · Linux/)).toBeNull()
  })
  it('shows a friendly device name and keeps the raw user agent in collapsed technical details', async () => {
    api.mockResolvedValue([...records, { id: 'ios', device: IOS, ipAddress: null, lastActivityAt: '2026-01-03T12:00:00Z', isCurrent: false }, { id: 'none', device: null, ipAddress: null, lastActivityAt: '2026-01-04T12:00:00Z', isCurrent: false }])
    mount(<SessionsPage />)
    expect(await screen.findByText('Chrome · Windows')).toBeInTheDocument()
    expect(screen.getByText('Mobil Safari · iOS')).toBeInTheDocument()
    expect(screen.getByText('Bilinmeyen cihaz')).toBeInTheDocument()
    expect(screen.queryByText(CH)).not.toBeInTheDocument()
    await rowAction('Chrome · Windows', 'Teknik ayrıntılar')
    const panel = await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })
    expect(within(panel).getByText(CH, { exact: false })).toBeInTheDocument()
  })

  it('puts ending all sessions beside the settings table heading, with no danger card', async () => {
    const { container } = mount(<SessionsPage embedded />)
    await screen.findByText(/Firefox · Linux/)
    const section = screen.getByRole('region', { name: 'Oturumlarım' })
    expect(screen.queryByRole('region', { name: 'Tehlikeli bölge' })).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
    await userEvent.click(within(section).getByRole('button', { name: 'Tüm oturumları sonlandır' }))
    const dialog = screen.getByRole('alertdialog')
    expect(within(dialog).getByText('Bu cihaz dahil tüm cihazlarda çıkış yapılır.')).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Tüm oturumları sonlandır' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('auth/sessions', { method: 'DELETE' }))
    await waitFor(() => expect(clearAuth).toHaveBeenCalledOnce())
  })
  it('lists devices and revokes another session without clearing authentication', async () => {
    mount(<SessionsPage />)
    expect(await screen.findByText(/Firefox · Linux/)).toBeInTheDocument()
    expect(screen.getByText('127.0.0.1', { exact: false })).toBeInTheDocument()
    expect(screen.getByText('Bu oturum')).toBeInTheDocument()
    await rowAction('Chrome · Windows', 'Oturumu sonlandır')
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('auth/sessions/other', { method: 'DELETE' }))
    expect(clearAuth).not.toHaveBeenCalled()
  })
  it.each([['current', 'Firefox · Linux', 'auth/sessions/current'], ['all', 'Tüm oturumları sonlandır', 'auth/sessions']])('clears authentication when revoking %s', async (kind, target, path) => {
    mount(<SessionsPage />)
    await screen.findByText(/Firefox · Linux/)
    if (kind === 'all') await userEvent.click(screen.getByRole('button', { name: target }))
    else await rowAction(target, 'Oturumu sonlandır')
    const dialog = screen.getByRole('alertdialog')
    await userEvent.click(within(dialog).getByRole('button', { name: kind === 'all' ? target : 'Oturumu sonlandır' }))
    await waitFor(() => expect(clearAuth).toHaveBeenCalledOnce())
    expect(api).toHaveBeenCalledWith(path, { method: 'DELETE' })
  })
  it('keeps authentication on a failed revoke', async () => {
    api.mockImplementation(async (_path, options) => { if (options?.method === 'DELETE') throw new Error('failure'); return records })
    mount(<SessionsPage />)
    await screen.findByText(/Firefox · Linux/)
    await rowAction('Firefox · Linux', 'Oturumu sonlandır')
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('auth/sessions/current', { method: 'DELETE' }))
    expect(clearAuth).not.toHaveBeenCalled()
  })
  it('passes the remember-me choice to login', async () => {
    mount(<LoginPage />)
    await userEvent.type(screen.getByLabelText(/^Kullanıcı adı( \*)?$/), 'owner')
    await userEvent.type(screen.getByLabelText(/^Şifre( \*)?$/), 'password')
    await userEvent.click(screen.getByLabelText('Beni hatırla'))
    await userEvent.click(screen.getByRole('button', { name: 'Giriş yap' }))
    await waitFor(() => expect(login).toHaveBeenCalledWith('owner', 'password', true))
  })
  it.each([1023, 1024])('can end one session at %i px', async (width) => {
    setViewportWidth(width)
    mount(<SessionsPage />)
    expect(await screen.findByRole('button', { name: 'Tüm oturumları sonlandır' })).toBeInTheDocument()
    const device = await screen.findByText(/Firefox · Linux/)
    const row = device.closest('li, tr') as HTMLElement
    if (width < 1024) {
      await userEvent.click(within(row).getByRole('button', { name: 'Oturumu sonlandır' }))
    } else {
      await userEvent.click(within(row).getByRole('button', { name: /İşlemler/ }))
      await userEvent.click(await screen.findByRole('menuitem', { name: 'Oturumu sonlandır' }))
    }
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('auth/sessions/current', { method: 'DELETE' }))
  })
})
