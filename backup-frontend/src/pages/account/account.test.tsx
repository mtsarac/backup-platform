import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route, Navigate } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ThemeProvider } from '@/components/theme-provider'
import { AccountShell } from '@/components/layout/account-shell'
import { renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { axeViolations } from '@/test/axe'
import { AccountLayout, AccountTabs } from './account-layout'
import { AccountPage } from './account-page'
import { setViewportWidth } from '@/test/viewport'

const tree = <>
  <Route path="/account" element={<ThemeProvider><AccountShell /></ThemeProvider>}>
    <Route element={<AccountLayout />}>
      <Route index element={<AccountPage />} />
      {['sessions', 'security', 'passkeys'].map((page) => <Route key={page} path={page} element={<><AccountTabs /><p>{page} page</p></>} />)}
    </Route>
  </Route>
  {['sessions', 'security', 'passkeys'].map((page) => <Route key={page} path={`/${page}`} element={<Navigate to={`/account/${page}`} replace />} />)}
</>

let deletionRequested = false
const requestedAt = '2026-12-12T00:00:00Z'
const deleteAfter = '2027-01-11T00:00:00Z'
function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function deletionResponse() {
  return { requested: deletionRequested, requestedAt: deletionRequested ? requestedAt : null, deleteAfter: deletionRequested ? deleteAfter : null }
}

beforeEach(() => {
  deletionRequested = false
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(String(input), init)
    const url = new URL(request.url)
    if (url.pathname === '/api/auth/antiforgery') return json({ requestToken: 'token', headerName: 'X-CSRF-TOKEN' })
    if (url.pathname === '/api/me/deletion') {
      if (request.method === 'POST') { deletionRequested = true; return json(deletionResponse(), 202) }
      if (request.method === 'DELETE') { deletionRequested = false; return new Response(null, { status: 204 }) }
      return json(deletionResponse())
    }
    throw new Error(`Unexpected request: ${request.method} ${url.pathname}`)
  }))
})

describe('Account settings', () => {
  it('shows profile facts from the signed-in user and signs out', async () => {
    const { auth } = renderPlatform(null, { path: '/account', routes: tree })
    expect(await screen.findByRole('heading', { name: 'Hesap', level: 1 })).toBeInTheDocument()
    expect(screen.getAllByText('Platform Operatörü').length).toBeGreaterThan(0)
    await userEvent.click(screen.getByRole('button', { name: 'Çıkış' }))
    expect(auth.logout).toHaveBeenCalled()
  })

  it('puts the page header before the account tabs', async () => {
    renderPlatform(null, { path: '/account', routes: tree })
    const heading = await screen.findByRole('heading', { name: 'Hesap', level: 1 })
    const tabs = screen.getByRole('navigation', { name: 'Hesap ayarları' })
    expect(heading.compareDocumentPosition(tabs) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it('has no axe violations on the account page', async () => {
    const { container } = renderPlatform(null, { path: '/account', routes: tree, user: tenantOwner })
    await screen.findByRole('heading', { name: 'Hesap', level: 1 })
    expect(await axeViolations(container)).toEqual([])
  })

  it('does not show a role on the tenant account page', async () => {
    renderPlatform(null, { path: '/account', routes: tree, user: tenantOwner })
    expect(await screen.findByRole('heading', { name: 'Hesap', level: 1 })).toBeInTheDocument()
    expect(screen.queryByText('Rol')).not.toBeInTheDocument()
    expect(screen.queryByText('Kullanıcı yöneticisi')).not.toBeInTheDocument()
  })

  it('marks the open sub-page current in the sub-navigation and the settings entry in the sidebar', async () => {
    renderPlatform(null, { path: '/account/security', routes: tree })
    const tabs = within(await screen.findByRole('navigation', { name: 'Hesap ayarları' }))
    expect(tabs.getByRole('list')).toHaveClass('overflow-x-auto')
    expect(tabs.getAllByRole('link').map((link) => [link.textContent, link.getAttribute('href')])).toEqual([
      ['Hesap', '/account'], ['Oturumlarım', '/account/sessions'], ['Güvenlik', '/account/security'], ['Geçiş anahtarları', '/account/passkeys'],
    ])
    expect(tabs.getByRole('link', { current: 'page' })).toHaveTextContent('Güvenlik')
    expect(within(screen.getAllByRole('navigation', { name: 'Ana gezinme' })[0]!.closest('aside')!).getByRole('link', { current: 'page' })).toHaveTextContent('Ayarlar')
  })

  it.each(['sessions', 'security', 'passkeys'])('redirects the legacy /%s URL to its /account page', async (page) => {
    renderPlatform(null, { path: `/${page}`, routes: tree })
    expect(await screen.findByText(`${page} page`)).toBeInTheDocument()
  })

  it('requests account deletion after confirmation and clears the session', async () => {
    const { auth } = renderPlatform(null, { path: '/account', routes: tree })
    await userEvent.click(await screen.findByRole('button', { name: 'Hesabımı sil' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Silme talebini gönder' }))
    await waitFor(() => expect(auth.clearAuth).toHaveBeenCalled())
    expect(await screen.findByRole('button', { name: 'Silme talebini iptal et' })).toBeInTheDocument()
  })

  it('cancels a pending account deletion request', async () => {
    deletionRequested = true
    renderPlatform(null, { path: '/account', routes: tree })
    await userEvent.click(await screen.findByRole('button', { name: 'Silme talebini iptal et' }))
    expect(await screen.findByRole('button', { name: 'Hesabımı sil' })).toBeInTheDocument()
  })
  it.each([1023, 1024])('offers account deletion only from 1024 px (%i)', async (width) => {
    setViewportWidth(width)
    renderPlatform(null, { path: '/account', routes: tree })
    await screen.findByRole('heading', { name: 'Hesap', level: 1 })
    if (width >= 1024) {
      expect(screen.getByRole('button', { name: 'Hesabımı sil' })).toBeInTheDocument()
    } else {
      expect(screen.queryByRole('button', { name: 'Hesabımı sil' })).not.toBeInTheDocument()
      expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
      expect(vi.mocked(fetch).mock.calls.filter(([input, init]) => String(input).includes('/api/me/deletion') && (init?.method === 'POST' || init?.method === 'DELETE'))).toHaveLength(0)
    }
  })
})
