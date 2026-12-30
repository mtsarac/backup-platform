import { act, screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom'
import { AppRoutes } from '@/App'
import { ThemeProvider } from '@/components/theme-provider'
import { AuthProvider } from './auth-provider'
import { useAuth } from './use-auth'
import { ApiError, apiRequest, resetAntiforgery } from '@/lib/api/client'

function AuthProbe() {
  const auth = useAuth()
  return <><p>{auth.isLoading ? 'Loading' : auth.user?.displayName ?? 'Anonymous'}</p><p>{auth.tenants.map(item => item.name).join(',')}</p><p>{auth.sessionExpired ? 'Session expired' : ''}</p><button onClick={() => { void auth.login('owner', 'typed-password', true) }}>Login</button><button onClick={() => { void auth.loginWithPasskey?.(true, 'owner') }}>Passkey with username</button><button onClick={() => { void auth.loginWithPasskey?.(false) }}>Passkey without username</button><button onClick={() => { void auth.verifySecondFactor?.() }}>Verify passkey</button><button onClick={() => { void auth.logout() }}>Logout</button></>
}
let authenticated = false
let secondFactorRequired = false
let passwordChangeRequired = false
let halfSession = false
const passkeyOptions = { challenge: 'AQID', rpId: 'example.com', allowCredentials: [{ id: 'BAU', type: 'public-key' }], userVerification: 'required' }
let requests: Request[] = []
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
beforeEach(() => {
  authenticated = false
  secondFactorRequired = false
  passwordChangeRequired = false
  halfSession = false
  requests = []
  resetAntiforgery()
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init)
    requests.push(request)
    const path = new URL(request.url).pathname
    if (path === '/api/auth/antiforgery') return json({ requestToken: authenticated ? 'signed-in-token' : 'anonymous-token', headerName: 'X-CSRF-TOKEN' })
    if (path === '/api/setup/status') return json({ required: false })
    if (path === '/api/auth/login') {
      if (secondFactorRequired) return json({ secondFactorRequired: true })
      authenticated = true
      if (passwordChangeRequired) return json({ passwordChangeRequired: true })
      return new Response(null, { status: 204 })
    }
    if (path === '/api/auth/passkeys/login/options' || path === '/api/auth/passkeys/second-factor/options') return json({ options: passkeyOptions, challengeId: '44444444-4444-4444-8444-444444444444' })
    if (path === '/api/auth/passkeys/login' || path === '/api/auth/passkeys/second-factor') {
      authenticated = true
      return new Response(null, { status: 204 })
    }
    if (path === '/api/auth/logout') { authenticated = false; halfSession = false; return new Response(null, { status: 204 }) }
    if (path === '/api/auth/session') {
      if (halfSession) return json({ authenticated: false, restricted: true, user: null })
      if (!authenticated) return json({ authenticated: false, restricted: null, user: null })
      return json({ authenticated: true, restricted: null, user: { userId: '11111111-1111-4111-8111-111111111111', displayName: 'Real Owner', role: 'UserAdmin', isPlatformAdmin: false } })
    }
    if (halfSession) return json({}, 403)
    if (!authenticated) return json({}, 401)
    if (path === '/api/me/tenants') return json([{ tenantId: '22222222-2222-4222-8222-222222222222', name: 'Tenant A' }])
    if (path.startsWith('/api/notifications/in-app')) return json([])
    return json({ userId: '11111111-1111-4111-8111-111111111111', displayName: 'Real Owner', role: 'UserAdmin', isPlatformAdmin: false })
  }))
})
afterEach(() => vi.unstubAllGlobals())
describe('cookie session UI', () => {
  it('probes /api/auth/session with 200 instead of hitting /api/me with 401 when signed out', async () => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><AuthProbe /></AuthProvider></QueryClientProvider>)
    expect(await screen.findByText('Anonymous')).toBeInTheDocument()
    const paths = requests.map(request => new URL(request.url).pathname)
    expect(paths).toContain('/api/auth/session')
    expect(paths).not.toContain('/api/me')
    cache.clear()
  })
  it.each([
    { mode: 'passwordless with username', button: 'Passkey with username', optionsPath: '/api/auth/passkeys/login/options', assertionPath: '/api/auth/passkeys/login', optionsBody: { loginIdentifier: 'owner' }, rememberMe: true, secondFactor: false },
    { mode: 'passwordless without username', button: 'Passkey without username', optionsPath: '/api/auth/passkeys/login/options', assertionPath: '/api/auth/passkeys/login', optionsBody: {}, rememberMe: false, secondFactor: false },
    { mode: 'second-factor', button: 'Verify passkey', optionsPath: '/api/auth/passkeys/second-factor/options', assertionPath: '/api/auth/passkeys/second-factor', optionsBody: undefined, rememberMe: undefined, secondFactor: true },
  ])('establishes a session using $mode passkey authentication', async ({ button, optionsPath, assertionPath, optionsBody, rememberMe, secondFactor }) => {
    secondFactorRequired = secondFactor
    const get = vi.fn().mockResolvedValue({
      id: 'credential-id',
      rawId: new Uint8Array([4, 5]).buffer,
      type: 'public-key',
      response: {
        authenticatorData: new Uint8Array([6]).buffer,
        clientDataJSON: new Uint8Array([7]).buffer,
        signature: new Uint8Array([8]).buffer,
        userHandle: new Uint8Array([9]).buffer,
      },
    })
    const navigatorWithCredentials = Object.create(navigator)
    Object.defineProperty(navigatorWithCredentials, 'credentials', { value: { get } })
    vi.stubGlobal('navigator', navigatorWithCredentials)
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><AuthProbe /></AuthProvider></QueryClientProvider>)
    await screen.findByText('Anonymous')

    if (secondFactor) {
      await userEvent.click(screen.getByText('Login'))
      await waitFor(() => expect(requests.some(request => new URL(request.url).pathname === '/api/auth/login')).toBe(true))
      expect(screen.getByText('Anonymous')).toBeInTheDocument()
    }
    await userEvent.click(screen.getByText(button))
    expect(await screen.findByText('Real Owner')).toBeInTheDocument()
    expect(await screen.findByText('Tenant A')).toBeInTheDocument()

    const optionsRequest = requests.find(request => new URL(request.url).pathname === optionsPath)!
    const assertionRequest = requests.find(request => new URL(request.url).pathname === assertionPath)!
    expect(optionsRequest.method).toBe('POST')
    expect(optionsBody === undefined ? await optionsRequest.clone().text() : await optionsRequest.clone().json()).toEqual(optionsBody === undefined ? '' : optionsBody)
    expect(get).toHaveBeenCalledOnce()
    expect(get).toHaveBeenCalledWith({ publicKey: {
      challenge: new Uint8Array([1, 2, 3]).buffer,
      rpId: 'example.com',
      allowCredentials: [{ id: new Uint8Array([4, 5]).buffer, type: 'public-key' }],
      userVerification: 'required',
      timeout: undefined,
    } })
    expect(assertionRequest.method).toBe('POST')
    expect(await assertionRequest.clone().json()).toEqual({
      challengeId: '44444444-4444-4444-8444-444444444444',
      response: { id: 'credential-id', rawId: 'BAU', type: 'public-key', response: { authenticatorData: 'Bg', clientDataJSON: 'Bw', signature: 'CA', userHandle: 'CQ' } },
      ...(rememberMe === undefined ? {} : { rememberMe }),
    })
    expect(requests.indexOf(optionsRequest)).toBeLessThan(requests.indexOf(assertionRequest))
    expect(requests.slice(requests.indexOf(assertionRequest) + 1).map(request => new URL(request.url).pathname)).toEqual(['/api/me', '/api/me/tenants'])
    cache.clear()
  })
  it('loads real membership after login, refreshes CSRF for logout, and clears resource cache', async () => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><AuthProbe /></AuthProvider></QueryClientProvider>)
    expect(await screen.findByText('Anonymous')).toBeInTheDocument()
    expect(screen.queryByText('Session expired')).not.toBeInTheDocument()
    await userEvent.click(screen.getByText('Login'))
    expect(await screen.findByText('Real Owner')).toBeInTheDocument()
    expect(await requests.find(request => request.url.endsWith('/auth/login'))?.clone().json()).toEqual({ loginIdentifier: 'owner', password: 'typed-password', rememberMe: true })
    expect(screen.getByText('Tenant A')).toBeInTheDocument()
    cache.setQueryData(['tenant', 'tenant-a', 'backup-runs'], ['private run'])
    cache.setQueryData(['platform', 'summary'], { tenants: 1 })
    await userEvent.click(screen.getByText('Logout'))
    expect(await screen.findByText('Anonymous')).toBeInTheDocument()
    expect(cache.getQueryData(['tenant', 'tenant-a', 'backup-runs'])).toBeUndefined()
    expect(cache.getQueryData(['platform', 'summary'])).toBeUndefined()
    expect(requests.find(request => request.url.endsWith('/auth/logout'))?.headers.get('X-CSRF-TOKEN')).toBe('signed-in-token')
    expect(localStorage.getItem('token')).toBeNull()
    cache.clear()
  })
  it('uses a fresh CSRF token for the forced first-login password change', async () => {
    passwordChangeRequired = true
    let auth: ReturnType<typeof useAuth> | undefined
    const Capture = () => { auth = useAuth(); return null }
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><Capture /></AuthProvider></QueryClientProvider>)
    await waitFor(() => expect(auth?.isLoading).toBe(false))
    await act(async () => { await auth?.login('owner', 'typed-password', false) })
    await apiRequest('auth/change-password', { method: 'POST', json: { currentPassword: 'typed-password', newPassword: 'another-password' } })
    expect(requests.find(request => request.url.endsWith('/auth/change-password'))?.headers.get('X-CSRF-TOKEN')).toBe('signed-in-token')
    cache.clear()
  })
  it('treats a half-finished sign-in (password change pending, /me answers 403) as signed out, not as a load error', async () => {
    halfSession = true
    let auth: ReturnType<typeof useAuth> | undefined
    const Capture = () => { auth = useAuth(); return null }
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><Capture /></AuthProvider></QueryClientProvider>)
    await waitFor(() => expect(auth?.isLoading).toBe(false))
    expect(auth?.error).toBeNull()
    expect(auth?.isAuthenticated).toBe(false)
    expect(requests.some(request => request.url.endsWith('/auth/logout'))).toBe(true)
    cache.clear()
  })
  it('restores existing cookie session and expires it on resource401, not403', async () => {
    authenticated = true
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(<QueryClientProvider client={cache}><AuthProvider><AuthProbe /></AuthProvider></QueryClientProvider>)
    await screen.findByText('Real Owner')
    await screen.findByText('Tenant A')
    const fetch = vi.mocked(globalThis.fetch)
    fetch.mockResolvedValueOnce(json({}, 403))
    await expect(apiRequest('forbidden')).rejects.toBeInstanceOf(ApiError)
    expect(screen.getByText('Real Owner')).toBeInTheDocument()
    cache.setQueryData(['tenant', 'tenant-a', 'backup-runs'], ['private run'])
    cache.setQueryData(['platform', 'summary'], { tenants: 1 })
    fetch.mockResolvedValueOnce(json({}, 401))
    await act(async () => { await apiRequest('expired').catch(() => undefined) })
    await waitFor(() => expect(screen.getByText('Anonymous')).toBeInTheDocument())
    expect(screen.getByText('Session expired')).toBeInTheDocument()
    expect(cache.getQueryData(['tenant', 'tenant-a', 'backup-runs'])).toBeUndefined()
    expect(cache.getQueryData(['platform', 'summary'])).toBeUndefined()
    cache.clear()
  })
  it('returns to the requested protected deep link after sign-in, and clears it on explicit logout (#241)', async () => {
    const LocationEcho = () => {
      const loc = useLocation()
      const navigate = useNavigate()
      return <><output data-testid="loc">{loc.pathname}{loc.search}</output><button type="button" onClick={() => navigate('/account')}>Go Account</button></>
    }
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(
      <QueryClientProvider client={cache}>
        <ThemeProvider>
          <MemoryRouter initialEntries={['/tenants/22222222-2222-4222-8222-222222222222/settings?tab=general']}>
            <AuthProvider>
              <LocationEcho />
              <AppRoutes />
            </AuthProvider>
          </MemoryRouter>
        </ThemeProvider>
      </QueryClientProvider>,
    )
    const userField = await screen.findByRole('textbox', { name: /^Kullanıcı adı( \*)?$/ })
    expect(screen.getByTestId('loc')).toHaveTextContent('/login')

    await userEvent.type(userField, 'owner')
    await userEvent.type(screen.getByLabelText(/^Şifre( \*)?$/), 'typed-password')
    await userEvent.click(screen.getByRole('button', { name: 'Giriş yap' }))

    await waitFor(() => expect(screen.getByTestId('loc')).toHaveTextContent('/tenants/22222222-2222-4222-8222-222222222222/settings?tab=general'))

    await userEvent.click(screen.getByRole('button', { name: 'Go Account' }))
    await screen.findByRole('link', { name: 'Çalışma alanlarına dön' })
    await userEvent.click(await screen.findByRole('button', { name: 'Çıkış' }))
    await waitFor(() => expect(screen.getByTestId('loc')).toHaveTextContent('/login'))

    await userEvent.type(await screen.findByRole('textbox', { name: /^Kullanıcı adı( \*)?$/ }), 'owner')
    await userEvent.type(screen.getByLabelText(/^Şifre( \*)?$/), 'typed-password')
    await userEvent.click(screen.getByRole('button', { name: 'Giriş yap' }))

    await waitFor(() => expect(screen.getByTestId('loc')).toHaveTextContent('/tenants/22222222-2222-4222-8222-222222222222'))
    expect(screen.getByTestId('loc')).not.toHaveTextContent('/account')
    cache.clear()
  })
})
