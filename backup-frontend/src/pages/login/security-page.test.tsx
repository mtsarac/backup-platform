import { screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import { DataRouter } from '@/test/data-router'
import { describe, expect, it, vi, beforeEach } from 'vitest'
import { userEvent } from '@testing-library/user-event'
import { axeViolations } from '@/test/axe'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { setViewportWidth } from '@/test/viewport'
import { SecurityPage } from './security-page'
import * as client from '@/lib/api/client'

const apiMock = vi.fn()

vi.mock('@/lib/api/client', async (importOriginal) => ({
  ...await importOriginal<typeof client>(),
  apiRequest: (...args: unknown[]) => apiMock(...args),
}))

function view(cache: QueryClient) {
  return (
    <QueryClientProvider client={cache}>
      <DataRouter>
        <SecurityPage />
      </DataRouter>
    </QueryClientProvider>
  )
}

function mount() {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return { cache, ...render(view(cache)) }
}

const openPassword = async () => userEvent.click(await screen.findByRole('button', { name: 'Değiştir: Şifre' }))

describe('SecurityPage', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })
  it('has no axe violations', async () => {
    apiMock.mockImplementation(async (path) => path === 'auth/security' ? { hasTotp: false, remainingRecoveryCodes: 0 } : {})
    const { container } = mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    expect(await axeViolations(container)).toEqual([])
  })

  it('changes the own password with the live rules field and the current password check', async () => {
    apiMock.mockImplementation(async (path: string) => path === 'auth/security' ? { hasTotp: false, remainingRecoveryCodes: 0 } : {})
    mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    await openPassword()
    await userEvent.type(screen.getByLabelText(/^Mevcut şifre/), 'old-password')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre$/), 'a-strong-password')
    expect(screen.getByRole('list', { name: 'Parola kuralları' })).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)/), 'a-strong-password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi değiştir' }))
    await waitFor(() => expect(apiMock).toHaveBeenCalledWith('auth/change-password', { method: 'POST', json: { currentPassword: 'old-password', newPassword: 'a-strong-password' } }))
    expect(await screen.findByText('Şifreniz değiştirildi.')).toBeInTheDocument()
  })

  it('shows a common password refusal at the field and refuses a mismatched confirmation', async () => {
    apiMock.mockImplementation(async (path: string) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/change-password') throw new client.ApiError(400, { error: 'password_common_or_breached' })
      return {}
    })
    mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    await openPassword()
    await userEvent.type(screen.getByLabelText(/^Mevcut şifre/), 'old-password')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre$/), 'password')
    expect(screen.queryByRole('listitem', { name: /Yaygın bir parola değil/ })).not.toBeInTheDocument()
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)/), 'different')
    expect(screen.getByText('Yeni şifreler eşleşmiyor.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Şifreyi değiştir' })).toBeDisabled()
    await userEvent.clear(screen.getByLabelText(/^Yeni şifre \(tekrar\)/))
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)/), 'password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi değiştir' }))
    const field = screen.getByLabelText(/^Yeni şifre$/)
    expect(await screen.findByText(/çok yaygın veya sızdırılmış/)).toBeInTheDocument()
    expect(field).toHaveAttribute('aria-invalid', 'true')
    await userEvent.type(field, 'x')
    expect(screen.queryByText(/çok yaygın veya sızdırılmış/)).not.toBeInTheDocument()
    expect(field).not.toHaveAttribute('aria-invalid', 'true')
  })

  it('says email recovery is unavailable when the account has no email', async () => {
    apiMock.mockImplementation(async (path) => path === 'auth/security' ? { hasTotp: false, hasEmail: false, emailVerified: false, remainingRecoveryCodes: 0 } : {})
    mount()
    expect(await screen.findByText(/E-posta adresiniz yok\. E-posta ile parola sıfırlama kullanılamaz/)).toBeInTheDocument()
  })

  it('shows enrollment button when TOTP is not active', async () => {
    apiMock.mockImplementation(async (path) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      return {}
    })

    mount()
    expect(await screen.findByRole('heading', { name: 'Güvenlik ayarları' })).toBeInTheDocument()
    expect(await screen.findByRole('button', { name: 'TOTP etkinleştir' })).toBeInTheDocument()
    expect(screen.queryByText(/Kalan kullanılabilir kurtarma kodu/)).not.toBeInTheDocument()
  })

  it('offers recovery code management for a passkey without TOTP', async () => {
    apiMock.mockResolvedValue({ hasTotp: false, hasPasskeys: true, remainingRecoveryCodes: 9 })
    mount()
    expect(await screen.findByText(/Kalan kullanılabilir kurtarma kodu: 9/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Kurtarma kodlarını yeniden oluştur' })).toBeInTheDocument()
  })

  it.each([
    [400, 'current_password_incorrect', 'Mevcut şifreniz hatalı.'],
    [400, 'invalid_verification_code', 'Doğrulama kodu hatalı veya süresi dolmuş.'],
    [429, 'too_many_attempts', 'Çok fazla başarısız deneme'],
  ])('explains enrollment errors in the dialog', async (status, code, message) => {
    apiMock.mockImplementation(async (path) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/security/totp/setup') return { setupToken: 'token', manualEntryKey: 'JBSWY3DPEHPK3PXP', qrSvg: '<svg></svg>' }
      if (path === 'auth/security/totp/enroll') throw new client.ApiError(status, { error: code })
      return {}
    })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'TOTP etkinleştir' }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.type(within(dialog).getByLabelText(/^Mevcut şifreniz( \*)?$/), 'password')
    await userEvent.type(within(dialog).getByLabelText(/^Doğrulama kodu( \*)?$/), '123456')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Doğrula ve etkinleştir' }))
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(message)
  })

  it('completes TOTP enrolment and shows single-use recovery codes', async () => {
    apiMock.mockImplementation(async (path, options) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/security/totp/setup') {
        return {
          setupToken: 'test-setup-token',
          manualEntryKey: 'JBSWY3DPEHPK3PXP',
          qrUri: 'otpauth://totp/test',
          qrSvg: '<svg data-testid="qr-svg"></svg>',
        }
      }
      if (path === 'auth/security/totp/enroll' && options?.method === 'POST') {
        return {
          recoveryCodes: ['CODE-1111-2222', 'CODE-3333-4444'],
        }
      }
      return {}
    })

    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'TOTP etkinleştir' }))

    expect(await screen.findByRole('heading', { name: 'İki faktörlü doğrulama kurulumu' })).toBeInTheDocument()
    expect(screen.getByText('JBSWY3DPEHPK3PXP')).toBeInTheDocument()

    const dialog = screen.getByRole('dialog')
    await userEvent.click(within(dialog).getByLabelText(/^Mevcut şifreniz( \*)?$/))
    await userEvent.paste('my-password')
    await userEvent.click(within(dialog).getByLabelText(/^Doğrulama kodu( \*)?$/))
    await userEvent.paste('654321')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Doğrula ve etkinleştir' }))

    expect(apiMock).toHaveBeenCalledWith('auth/security/totp/enroll', {
      method: 'POST',
      json: {
        setupToken: 'test-setup-token',
        code: '654321',
        currentPassword: 'my-password',
      },
    })

    expect(await screen.findByRole('heading', { name: 'Kurtarma kodlarınız' })).toBeInTheDocument()
    expect(screen.getByText('CODE-1111-2222')).toBeInTheDocument()
    expect(screen.getByText('CODE-3333-4444')).toBeInTheDocument()

    await userEvent.click(screen.getByRole('checkbox', { name: 'Kodları güvenli bir yere kaydettim.' }))
    await userEvent.click(screen.getByRole('button', { name: 'Tamam' }))
    expect(screen.queryByRole('heading', { name: 'Kurtarma kodlarınız' })).not.toBeInTheDocument()
  })

  it('removes TOTP with current password or code verification', async () => {
    apiMock.mockImplementation(async (path, options) => {
      if (path === 'auth/security') return { hasTotp: true, remainingRecoveryCodes: 8 }
      if (path === 'auth/security/totp/remove' && options?.method === 'POST') return undefined
      return {}
    })

    mount()
    expect(await screen.findByText('Kalan kullanılabilir kurtarma kodu: 8')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'TOTP’yi kaldır' }))

    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('heading', { name: 'İki faktörlü doğrulamayı kaldır' })).toBeInTheDocument()

    await userEvent.type(within(dialog).getByLabelText(/^Mevcut şifre( \*)?$/), 'my-password')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaldır' }))

    expect(apiMock).toHaveBeenCalledWith('auth/security/totp/remove', {
      method: 'POST',
      json: {
        currentPassword: 'my-password',
        code: undefined,
      },
    })
  })

  it('regenerates recovery codes and displays new set', async () => {
    apiMock.mockImplementation(async (path, options) => {
      if (path === 'auth/security') return { hasTotp: true, remainingRecoveryCodes: 5 }
      if (path === 'auth/security/recovery-codes/regenerate' && options?.method === 'POST') {
        return { recoveryCodes: ['NEW-1111-2222', 'NEW-3333-4444'] }
      }
      return {}
    })

    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Kurtarma kodlarını yeniden oluştur' }))

    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('heading', { name: 'Kurtarma kodlarını yeniden oluştur' })).toBeInTheDocument()

    await userEvent.type(within(dialog).getByLabelText('Doğrulama kodu (TOTP)'), '112233')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Yeniden oluştur' }))

    expect(apiMock).toHaveBeenCalledWith('auth/security/recovery-codes/regenerate', {
      method: 'POST',
      json: {
        currentPassword: undefined,
        code: '112233',
      },
    })

    expect(await screen.findByRole('heading', { name: 'Kurtarma kodlarınız' })).toBeInTheDocument()
    expect(screen.getByText('NEW-1111-2222')).toBeInTheDocument()
    expect(screen.getByText('NEW-3333-4444')).toBeInTheDocument()
  })

  it('renders issued recovery codes inside an accessible dialog that moves focus in, ignores Escape and closes only after the saved confirmation (#244)', async () => {
    apiMock.mockImplementation(async (path, options) => {
      if (path === 'auth/security') return { hasTotp: true, remainingRecoveryCodes: 5 }
      if (path === 'auth/security/recovery-codes/regenerate' && options?.method === 'POST') {
        return { recoveryCodes: ['ESC-1111-2222', 'ESC-3333-4444'] }
      }
      return {}
    })

    mount()
    const regenTrigger = await screen.findByRole('button', { name: 'Kurtarma kodlarını yeniden oluştur' })
    await userEvent.click(regenTrigger)

    const regenDialog = await screen.findByRole('dialog', { name: 'Kurtarma kodlarını yeniden oluştur' })
    await userEvent.type(within(regenDialog).getByLabelText('Doğrulama kodu (TOTP)'), '112233')
    await userEvent.click(within(regenDialog).getByRole('button', { name: 'Yeniden oluştur' }))

    const codesDialog = await screen.findByRole('dialog', { name: 'Kurtarma kodlarınız' })
    expect(codesDialog).toBeInTheDocument()
    await waitFor(() => expect(codesDialog.contains(document.activeElement)).toBe(true))

    await userEvent.keyboard('{Escape}')
    expect(screen.getByRole('dialog', { name: 'Kurtarma kodlarınız' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Tamam' })).toBeDisabled()

    await userEvent.click(screen.getByRole('checkbox', { name: 'Kodları güvenli bir yere kaydettim.' }))
    await userEvent.click(screen.getByRole('button', { name: 'Tamam' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Kurtarma kodlarınız' })).not.toBeInTheDocument())
  })
  it('toggles the current password visibility in the remove and regenerate dialogs (#688)', async () => {
    apiMock.mockImplementation(async (path: string) => {
      if (path === 'auth/security') return { hasTotp: true, remainingRecoveryCodes: 8 }
      return {}
    })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'TOTP’yi kaldır' }))
    let dialog = await screen.findByRole('dialog')
    const removePassword = within(dialog).getByLabelText(/^Mevcut şifre( \*)?$/)
    await userEvent.type(removePassword, 'my-password')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Şifreyi göster' }))
    expect(removePassword).toHaveAttribute('type', 'text')
    expect(removePassword).toHaveValue('my-password')
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())

    await userEvent.click(screen.getByRole('button', { name: /Kurtarma kodlarını yeniden oluştur/ }))
    dialog = await screen.findByRole('dialog')
    const regenPassword = within(dialog).getByLabelText(/^Mevcut şifre( \*)?$/)
    expect(within(dialog).getByRole('button', { name: 'Şifreyi göster' })).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Şifreyi göster' }))
    expect(regenPassword).toHaveAttribute('type', 'text')
  })

  it('toggles the current password visibility in the enrollment dialog (#688)', async () => {
    apiMock.mockImplementation(async (path: string) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/security/totp/setup') return { setupToken: 'test-setup-token', manualEntryKey: 'JBSWY3DPEHPK3PXP', qrUri: 'otpauth://totp/test', qrSvg: '<svg data-testid="qr-svg"></svg>' }
      return {}
    })
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'TOTP etkinleştir' }))
    const dialog = await screen.findByRole('dialog')
    const password = within(dialog).getByLabelText(/^Mevcut şifreniz( \*)?$/)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Şifreyi göster' }))
    expect(password).toHaveAttribute('type', 'text')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Şifreyi gizle' }))
    expect(password).toHaveAttribute('type', 'password')
  })
  it.each([1023, 1024])('offers two-factor actions only from 1024 px while the password card stays (%i)', async (width) => {
    setViewportWidth(width)
    apiMock.mockImplementation(async (path) => {
      if (path === 'auth/security') return { hasTotp: true, hasPasskeys: true, hasEmail: true, emailVerified: false, remainingRecoveryCodes: 3 }
      if (path === 'auth/email-recovery') return { available: true }
      return {}
    })
    mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    expect(await screen.findByRole('button', { name: 'Doğrulama e-postası gönder' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Değiştir: Şifre' })).toBeVisible()
    if (width >= 1024) {
      expect(screen.getByRole('button', { name: 'TOTP’yi kaldır' })).toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Kurtarma kodlarını yeniden oluştur' })).toBeInTheDocument()
      expect(screen.queryByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).not.toBeInTheDocument()
    } else {
      expect(screen.queryByRole('button', { name: 'TOTP’yi kaldır' })).not.toBeInTheDocument()
      expect(screen.queryByRole('button', { name: 'Kurtarma kodlarını yeniden oluştur' })).not.toBeInTheDocument()
      expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
    }
    expect(apiMock).not.toHaveBeenCalledWith('auth/security/totp/setup', expect.anything())
    expect(apiMock).not.toHaveBeenCalledWith('auth/security/totp/remove', expect.anything())
    expect(apiMock).not.toHaveBeenCalledWith('auth/security/recovery-codes/regenerate', expect.anything())
  })

  it('keeps issued recovery codes visible after shrinking below 1024 px', async () => {
    setViewportWidth(1024)
    apiMock.mockImplementation(async (path, options) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/security/totp/setup') return { setupToken: 'token', manualEntryKey: 'JBSWY3DPEHPK3PXP', qrSvg: '<svg></svg>' }
      if (path === 'auth/security/totp/enroll' && options?.method === 'POST') return { recoveryCodes: ['CODE-1111-2222'] }
      return {}
    })
    const { cache, rerender } = mount()
    await userEvent.click(await screen.findByRole('button', { name: 'TOTP etkinleştir' }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.type(within(dialog).getByLabelText(/^Mevcut şifreniz( \*)?$/), 'my-password')
    await userEvent.type(within(dialog).getByLabelText(/^Doğrulama kodu( \*)?$/), '654321')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Doğrula ve etkinleştir' }))
    expect(await screen.findByText('CODE-1111-2222')).toBeInTheDocument()
    setViewportWidth(1023)
    rerender(view(cache))
    expect(screen.getByText('CODE-1111-2222')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Kodları kopyala' })).toBeInTheDocument()
  })

  it.each([1023, 1024])('changes the password at %i px with fillable fields and control targets', async (width) => {
    setViewportWidth(width)
    apiMock.mockImplementation(async (path) => path === 'auth/security' ? { hasTotp: false, remainingRecoveryCodes: 0 } : {})
    mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    await openPassword()
    const current = screen.getByLabelText(/^Mevcut şifre/)
    const next = screen.getByLabelText(/^Yeni şifre$/)
    const confirmation = screen.getByLabelText(/^Yeni şifre \(tekrar\)/)
    expect(current).toHaveAttribute('autocomplete', 'current-password')
    expect(next).toHaveAttribute('autocomplete', 'new-password')
    expect(confirmation).toHaveAttribute('autocomplete', 'new-password')
    expect(current.className).toContain('min-h-control')
    expect(screen.getByRole('button', { name: 'Şifreyi değiştir' }).className).toContain('min-h-control')
    await userEvent.type(current, 'old-password')
    await userEvent.type(next, 'a-strong-password')
    await userEvent.type(confirmation, 'a-strong-password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi değiştir' }))
    await waitFor(() => expect(apiMock).toHaveBeenCalledWith('auth/change-password', { method: 'POST', json: { currentPassword: 'old-password', newPassword: 'a-strong-password' } }))
    expect(await screen.findByText('Şifreniz değiştirildi.')).toBeInTheDocument()
  })

  it('shows a wrong current password error at the current password field', async () => {
    setViewportWidth(1023)
    apiMock.mockImplementation(async (path) => {
      if (path === 'auth/security') return { hasTotp: false, remainingRecoveryCodes: 0 }
      if (path === 'auth/change-password') throw new client.ApiError(400, { error: 'invalid_password' })
      return {}
    })
    mount()
    await screen.findByRole('heading', { name: 'Güvenlik ayarları' })
    await openPassword()
    const current = screen.getByLabelText(/^Mevcut şifre/)
    await userEvent.type(current, 'wrong-password')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre$/), 'a-strong-password')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)/), 'a-strong-password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi değiştir' }))
    expect(await screen.findByText('Parola geçersiz.')).toBeInTheDocument()
    expect(current).toHaveAttribute('aria-invalid', 'true')
  })

  it('asks before "back" throws away a typed password', async () => {
    setViewportWidth(1024)
    apiMock.mockImplementation(async (path) => path === 'auth/security' ? { hasTotp: false, remainingRecoveryCodes: 0 } : {})
    mount()
    await openPassword()
    expect(screen.getByRole('heading', { name: 'Şifre değiştir' })).toHaveFocus()
    await userEvent.type(screen.getByLabelText(/^Mevcut şifre/), 'old-password')
    await userEvent.click(screen.getByRole('button', { name: 'Giriş ve kurtarmaya dön' }))
    expect(screen.getByLabelText(/^Mevcut şifre/)).toHaveValue('old-password')
    await userEvent.click(await screen.findByRole('button', { name: 'Değişiklikleri at' }))
    expect(await screen.findByRole('button', { name: 'Değiştir: Şifre' })).toBeInTheDocument()
  })
})
