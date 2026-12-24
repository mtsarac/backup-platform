import { screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import * as client from '@/lib/api/client'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { DataRouter } from '@/test/data-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { AuthContext } from '@/features/auth/auth-context'
import { setViewportWidth } from '@/test/viewport'
import { PasskeysPage } from './passkeys-page'
import type { Passkey } from '@/features/auth/types'

const api = vi.hoisted(() => vi.fn())
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof client>(), apiRequest: api }))

const webauthnMock = vi.hoisted(() => ({
  createCredential: vi.fn(),
  getAssertion: vi.fn(),
  isWebAuthnSupported: vi.fn(() => true)
}))
vi.mock('@/features/auth/webauthn', () => webauthnMock)

const auth = {
  user: { userId: '11111111-1111-1111-1111-111111111111', displayName: 'Test User', role: 'UserAdmin' as const, isPlatformAdmin: false },
  tenants: [],
  isAuthenticated: true,
  isLoading: false,
  error: null,
  sessionExpired: false,
  login: vi.fn(),
  completeSecondFactor: vi.fn(),
  loginWithPasskey: vi.fn(),
  verifySecondFactor: vi.fn(),
  logout: vi.fn(),
  clearAuth: vi.fn(),
  refresh: vi.fn()
}

const mockPasskeys: Passkey[] = [
  { id: 'cred-1', name: 'Work YubiKey', createdAt: '2026-01-01T10:00:00Z', lastUsedAt: '2026-01-02T10:00:00Z' },
  { id: 'cred-2', name: 'MacBook Touch ID', createdAt: '2026-01-03T10:00:00Z', lastUsedAt: null }
]

function view(cache: QueryClient, ui: ReactNode, path = '/') {
  return (
    <QueryClientProvider client={cache}>
      <AuthContext.Provider value={auth}>
        <DataRouter path={path}>{ui}</DataRouter>
      </AuthContext.Provider>
    </QueryClientProvider>
  )
}

function mount(ui: ReactNode, path = '/') {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return { cache, ...render(view(cache, ui, path)) }
}

async function openRemove() {
  const row = screen.getByText('Work YubiKey').closest('tr')!
  await userEvent.click(within(row).getByRole('button', { name: /İşlemler/ }))
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Kaldır' }))
}

beforeEach(() => {
  vi.clearAllMocks()
  api.mockImplementation(async (path: string, options?: { method?: string; json?: unknown }) => {
    if (path === 'auth/passkeys' && (!options || !options.method || options.method === 'GET')) {
      return mockPasskeys
    }
    if (path === 'auth/passkeys/register/options') {
      return { options: { challenge: 'test-challenge' }, challengeId: 'test-cid' }
    }
    if (path === 'auth/passkeys/second-factor/options') {
      return { options: { challenge: 'verification' }, challengeId: 'verify-id' }
    }
    if (path === 'auth/passkeys/register') {
      return { id: 'cred-new', name: 'New Key', createdAt: '2026-01-04T10:00:00Z', recoveryCodes: ['ABCD-EFGH'] }
    }
    if (path.startsWith('auth/passkeys/') && options?.method === 'DELETE') {
      return undefined
    }
    return undefined
  })

  webauthnMock.createCredential.mockResolvedValue({
    id: 'mock-id',
    rawId: 'mock-raw-id',
    type: 'public-key',
    response: { attestationObject: 'mock-att', clientDataJSON: 'mock-client-data' }
  })
  webauthnMock.getAssertion.mockResolvedValue({ id: 'existing-key' })
})

afterEach(() => vi.restoreAllMocks())

describe('Passkeys management page', () => {
  it('has no axe violations', async () => {
    const { container } = mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    expect(await axeViolations(container)).toEqual([])
  })
  it('lists registered passkeys', async () => {
    mount(<PasskeysPage />)
    expect(await screen.findByText('Work YubiKey')).toBeInTheDocument()
    expect(screen.getByText('MacBook Touch ID')).toBeInTheDocument()
  })

  it('adds a new passkey with password verification', async () => {
    mount(<PasskeysPage />)
    expect(await screen.findByText('Work YubiKey')).toBeInTheDocument()

    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))

    const nameInput = screen.getByLabelText(/^Geçiş anahtarı adı( \*)?$/)
    const pwdInput = screen.getByLabelText(/^Mevcut şifreniz( \*)?$/)

    await userEvent.click(nameInput)
    await userEvent.paste('Home Key')
    await userEvent.click(pwdInput)
    await userEvent.paste('Correct-password-123!')

    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))

    await waitFor(() => {
      expect(api).toHaveBeenCalledWith('auth/passkeys/register/options', { method: 'POST' })
      expect(webauthnMock.createCredential).toHaveBeenCalled()
      expect(api).toHaveBeenCalledWith('auth/passkeys/register', expect.objectContaining({
        method: 'POST',
        json: expect.objectContaining({
          name: 'Home Key',
          currentPassword: 'Correct-password-123!'
        })
      }))
    })
    expect(await screen.findByText('ABCD-EFGH')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('checkbox', { name: 'Kodları güvenli bir yere kaydettim.' }))
    await userEvent.click(screen.getByRole('button', { name: 'Tamam' }))
    expect(screen.queryByText('ABCD-EFGH')).not.toBeInTheDocument()
  })

  it('offers no passkey verification when none is registered', async () => {
    api.mockImplementation(async (path: string) => (path === 'auth/passkeys' ? [] : undefined))
    mount(<PasskeysPage />)
    await screen.findByText('Henüz geçiş anahtarı eklenmedi.')
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    expect(screen.getByLabelText(/Mevcut şifreniz/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Geçiş anahtarıyla doğrula' })).toBeNull()
  })

  it('verifies with the existing passkey before creating a new credential', async () => {
    mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarıyla doğrula' }))
    await userEvent.click(screen.getByLabelText(/Geçiş anahtarı adı/))
    await userEvent.paste('Second Key')
    const order: string[] = []
    webauthnMock.getAssertion.mockImplementation(async () => { order.push('verify'); return { id: 'existing-key' } })
    webauthnMock.createCredential.mockImplementation(async () => { order.push('create'); return { id: 'new' } })
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(order).toEqual(['verify', 'create']))
  })

  it('creates no credential when the verification fails', async () => {
    webauthnMock.getAssertion.mockRejectedValue(new DOMException('cancelled', 'NotAllowedError'))
    mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarıyla doğrula' }))
    await userEvent.click(screen.getByLabelText(/Geçiş anahtarı adı/))
    await userEvent.paste('Second Key')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await screen.findByRole('alert')
    expect(webauthnMock.createCredential).not.toHaveBeenCalled()
  })

  it('verifies removal with an existing passkey instead of a password', async () => {
    mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    await openRemove()
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarıyla doğrula' }))
    await userEvent.click(screen.getByRole('button', { name: 'Kaldır' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('auth/passkeys/cred-1', {
      method: 'DELETE',
      json: { verificationChallengeId: 'verify-id', verificationResponse: { id: 'existing-key' } },
    }))
  })

  it('removes a passkey with password verification', async () => {
    mount(<PasskeysPage />)
    expect(await screen.findByText('Work YubiKey')).toBeInTheDocument()

    await openRemove()

    expect(screen.getByText(/Bu geçiş anahtarını kaldırmak istediğinizden emin misiniz\?/)).toBeInTheDocument()

    const pwdInput = screen.getByLabelText(/^Mevcut şifreniz( \*)?$/)
    await userEvent.type(pwdInput, 'Correct-password-123!')

    await userEvent.click(screen.getByRole('button', { name: 'Kaldır' }))

    await waitFor(() => {
      expect(api).toHaveBeenCalledWith('auth/passkeys/cred-1', {
        method: 'DELETE',
        json: { currentPassword: 'Correct-password-123!' }
      })
    })
  })

  it('keeps the session and shows an error alert when adding or removing a passkey with a wrong password (#257)', async () => {
    api.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (path === 'auth/passkeys' && (!options?.method || options.method === 'GET')) return mockPasskeys
      if (path === 'auth/passkeys/register/options') return { options: { challenge: 'test-challenge' }, challengeId: 'test-cid' }
      if (path === 'auth/passkeys/register') throw new client.ApiError(400, { error: 'invalid_password' })
      if (path.startsWith('auth/passkeys/') && options?.method === 'DELETE') throw new client.ApiError(400, { error: 'invalid_password' })
      return undefined
    })

    mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')

    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    await userEvent.type(screen.getByLabelText(/^Geçiş anahtarı adı( \*)?$/), 'Wrong Pwd Key')
    await userEvent.type(screen.getByLabelText(/^Mevcut şifreniz( \*)?$/), 'wrong-password')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Parola geçersiz.')
    expect(screen.getByLabelText(/^Geçiş anahtarı adı( \*)?$/)).toBeInTheDocument()
    expect(auth.clearAuth).not.toHaveBeenCalled()

    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Değişiklikleri at' }))
    await openRemove()
    await userEvent.type(screen.getByLabelText(/^Mevcut şifreniz( \*)?$/), 'wrong-password')
    await userEvent.click(screen.getByRole('button', { name: 'Kaldır' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Parola geçersiz.')
    expect(auth.clearAuth).not.toHaveBeenCalled()
  })
  it('toggles the current password visibility when adding and removing a passkey (#688)', async () => {
    mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    const addPassword = screen.getByLabelText(/^Mevcut şifreniz( \*)?$/)
    await userEvent.type(addPassword, 'Correct-password-123!')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi göster' }))
    expect(addPassword).toHaveAttribute('type', 'text')
    expect(addPassword).toHaveValue('Correct-password-123!')
    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Değişiklikleri at' }))

    await openRemove()
    const removePassword = screen.getByLabelText(/^Mevcut şifreniz( \*)?$/)
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi göster' }))
    expect(removePassword).toHaveAttribute('type', 'text')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi gizle' }))
    expect(removePassword).toHaveAttribute('type', 'password')
  })
  it.each([1023, 1024])('offers passkey changes only from 1024 px on a direct link (%i)', async (width) => {
    setViewportWidth(width)
    mount(<PasskeysPage />, '/account/passkeys')
    await screen.findByText('Work YubiKey')
    if (width >= 1024) {
      expect(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' })).toBeInTheDocument()
      expect(screen.getAllByRole('button', { name: /İşlemler/ })).toHaveLength(2)
    } else {
      expect(screen.queryByRole('button', { name: 'Geçiş anahtarı ekle' })).not.toBeInTheDocument()
      expect(screen.queryAllByRole('button', { name: /İşlemler/ })).toHaveLength(0)
      expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
    }
    expect(api).not.toHaveBeenCalledWith('auth/passkeys/register/options', expect.anything())
    expect(api.mock.calls.filter(([, options]) => options?.method === 'DELETE')).toHaveLength(0)
  })

  it('keeps issued recovery codes visible after shrinking below 1024 px', async () => {
    setViewportWidth(1024)
    const { cache, rerender } = mount(<PasskeysPage />)
    await screen.findByText('Work YubiKey')
    await userEvent.click(screen.getByRole('button', { name: 'Geçiş anahtarı ekle' }))
    await userEvent.type(screen.getByLabelText(/^Geçiş anahtarı adı( \*)?$/), 'New Key')
    await userEvent.type(screen.getByLabelText(/^Mevcut şifreniz( \*)?$/), 'Correct-password-123!')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByText('ABCD-EFGH')).toBeInTheDocument()
    setViewportWidth(1023)
    rerender(view(cache, <PasskeysPage />))
    expect(screen.getByText('ABCD-EFGH')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Kodları kopyala' })).toBeInTheDocument()
  })

  it('refreshes the security status after a passkey is removed', async () => {
    api.mockImplementation(async (path: string) => path === 'auth/passkeys' ? mockPasskeys : undefined)
    const { cache } = mount(<PasskeysPage />)
    const invalidate = vi.spyOn(cache, 'invalidateQueries')
    await screen.findByText('Work YubiKey')
    await openRemove()
    await userEvent.type(screen.getByLabelText(/^Mevcut şifreniz( \*)?$/), 'Correct-password-123!')
    await userEvent.click(screen.getByRole('button', { name: 'Kaldır' }))
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['auth', 'security'] }))
  })
})
