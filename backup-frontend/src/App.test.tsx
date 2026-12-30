import { screen } from '@testing-library/react'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { AppRoutes } from '@/App'
import { AuthProvider } from '@/features/auth/auth-provider'
import { axeViolations } from '@/test/axe'
import { resetAntiforgery } from '@/lib/api/client'

vi.mock('./pages/product/product-page', () => ({ ProductPage: () => <h1>Product page</h1> }))

let sessionStatus = 200
let authenticated = false
let setupRequired = false
let setupStatus = 200
let requestedPaths: string[] = []
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

function renderAt(path: string) {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={cache}><MemoryRouter initialEntries={[path]}><AuthProvider><AppRoutes /></AuthProvider></MemoryRouter></QueryClientProvider>)
  return cache
}

beforeEach(() => {
  sessionStatus = 200
  authenticated = false
  setupRequired = false
  setupStatus = 200
  requestedPaths = []
  resetAntiforgery()
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = new URL(new Request(input, init).url).pathname
    requestedPaths.push(path)
    if (path === '/api/auth/antiforgery') return json({ requestToken: 't', headerName: 'X-CSRF-TOKEN' })
    if (path === '/api/setup/status') return setupStatus === 200 ? json({ required: setupRequired }) : json({ error: 'unavailable' }, setupStatus)
    if (path === '/api/auth/session') {
      if (sessionStatus !== 200) return json({}, sessionStatus)
      return authenticated ? json({ authenticated: true, restricted: null, user: { userId: '11111111-1111-4111-8111-111111111111', displayName: 'Real Owner', role: 'UserAdmin', isPlatformAdmin: false } }) : json({ authenticated: false, restricted: null, user: null })
    }
    if (path === '/api/me/tenants') return json([{ tenantId: '22222222-2222-4222-8222-222222222222', name: 'Tenant A' }, { tenantId: '33333333-3333-4333-8333-333333333333', name: 'Tenant B' }])
    if (path.startsWith('/api/notifications/in-app')) return json([])
    return json({ userId: '11111111-1111-4111-8111-111111111111', displayName: 'Real Owner', role: 'UserAdmin', isPlatformAdmin: false })
  }))
})
afterEach(() => vi.unstubAllGlobals())

describe('root route', () => {
  it('shows the product page to a visitor at /', async () => {
    const cache = renderAt('/')
    expect(await screen.findByRole('heading', { name: 'Product page' })).toBeInTheDocument()
    cache.clear()
  })
  it('shows the retry screen, not the product page, when the session check fails', async () => {
    sessionStatus = 500
    const cache = renderAt('/')
    expect(await screen.findByRole('button', { name: 'Tekrar dene' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Product page' })).not.toBeInTheDocument()
    cache.clear()
  })
  it('sends a signed-in user to their panel instead of the product page', async () => {
    authenticated = true
    const cache = renderAt('/')
    expect(await screen.findByText('Tenant A')).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Product page' })).not.toBeInTheDocument()
    cache.clear()
  })
  it.each([429, 500])('opens for a signed-in user when setup/status answers %i without asking for it', async status => {
    authenticated = true
    setupStatus = status
    const cache = renderAt('/')
    expect(await screen.findByText('Tenant A')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Tekrar dene' })).not.toBeInTheDocument()
    expect(requestedPaths).not.toContain('/api/setup/status')
    cache.clear()
  })
  it('keeps the retry screen for a visitor when setup/status fails', async () => {
    setupStatus = 500
    const cache = renderAt('/')
    expect(await screen.findByRole('button', { name: 'Tekrar dene' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Product page' })).not.toBeInTheDocument()
    cache.clear()
  })
  it('still sends a visitor to login from a protected path', async () => {
    const cache = renderAt('/account')
    expect(await screen.findByRole('textbox', { name: /^Kullanıcı adı( \*)?$/ })).toBeInTheDocument()
    cache.clear()
  })
  it('leads every page to setup while no PlatformAdmin exists', async () => {
    setupRequired = true
    const cache = renderAt('/privacy')
    expect(await screen.findByRole('heading', { name: 'İlk kurulum' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Yönetici hesabı' })).toBeInTheDocument()
    cache.clear()
  })
  it('sends the setup page to sign-in after setup is complete', async () => {
    const cache = renderAt('/setup')
    expect(await screen.findByRole('heading', { name: 'Giriş yapın' })).toBeInTheDocument()
    cache.clear()
  })
  it('shows the privacy policy to a visitor at /privacy', async () => {
    const cache = renderAt('/privacy')
    expect(await screen.findByRole('heading', { name: 'Gizlilik politikası' })).toBeInTheDocument()
    cache.clear()
  })
  it('shows the not-found page to a visitor at an unknown path', async () => {
    const cache = renderAt('/no-such-page')
    expect(await screen.findByRole('heading', { name: 'Sayfa bulunamadı.' })).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
    cache.clear()
  })
  it('shows the not-found page to a signed-in user at an unknown path', async () => {
    authenticated = true
    const cache = renderAt('/no-such-page')
    expect(await screen.findByRole('heading', { name: 'Sayfa bulunamadı.' })).toBeInTheDocument()
    expect(screen.queryByText('Tenant A')).not.toBeInTheDocument()
    cache.clear()
  })
})
