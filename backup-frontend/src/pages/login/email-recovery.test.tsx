import { screen } from '@testing-library/react'
import { render } from '@/test/render'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { userEvent } from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ForgotPasswordPage } from './forgot-password-page'
import { setViewportWidth } from '@/test/viewport'
import { ResetPasswordPage } from './reset-password-page'
import { VerifyEmailPage } from './verify-email-page'
import { EmailVerificationRow } from './email-verification-card'
import * as client from '@/lib/api/client'

const apiMock = vi.fn()

vi.mock('@/lib/api/client', async (importOriginal) => ({
  ...await importOriginal<typeof client>(),
  apiRequest: (...args: unknown[]) => apiMock(...args),
}))

function mount(ui: React.ReactElement, url = '/') {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={cache}><MemoryRouter initialEntries={[url]}>{ui}</MemoryRouter></QueryClientProvider>)
}

describe('email recovery screens', () => {
  beforeEach(() => vi.clearAllMocks())

  it('reports email recovery as unavailable without offering the reset form', async () => {
    apiMock.mockResolvedValue({ available: false })
    mount(<ForgotPasswordPage />)
    expect(await screen.findByText(/E-posta ile kurtarma bu platformda kullanılamıyor/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Sıfırlama bağlantısı gönder' })).not.toBeInTheDocument()
  })

  it('shows the same confirmation after a reset request whatever the account', async () => {
    apiMock.mockImplementation(async (path: string) => (path === 'auth/email-recovery' ? { available: true } : { accepted: true }))
    mount(<ForgotPasswordPage />)
    await userEvent.type(await screen.findByLabelText(/Kullanıcı adı/), 'someone@example.com')
    await userEvent.click(screen.getByRole('button', { name: 'Sıfırlama bağlantısı gönder' }))
    expect(await screen.findByText(/eşleşiyorsa şifre sıfırlama bağlantısı gönderildi/)).toBeInTheDocument()
    expect(apiMock).toHaveBeenCalledWith('auth/password-reset/request', { method: 'POST', json: { loginIdentifier: 'someone@example.com' } })
  })

  it('completes a reset with the token from the link and rejects mismatched passwords locally', async () => {
    apiMock.mockResolvedValue(undefined)
    mount(<ResetPasswordPage />, '/reset-password?token=abc')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre( \*)?$/), 'a-long-passphrase-1')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/), 'different-passphrase-2')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi sıfırla' }))
    expect(await screen.findByText(/Yeni şifreler eşleşmiyor\./)).toBeInTheDocument()
    expect(apiMock).not.toHaveBeenCalled()

    await userEvent.clear(screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/))
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/), 'a-long-passphrase-1')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi sıfırla' }))
    expect(await screen.findByText(/Tüm oturumlarınız sonlandırıldı/)).toBeInTheDocument()
    expect(apiMock).toHaveBeenCalledWith('auth/password-reset/complete', { method: 'POST', json: { token: 'abc', newPassword: 'a-long-passphrase-1' } })
  })
  it('shows a server password rejection on the new password field, not as a banner', async () => {
    apiMock.mockRejectedValue(new client.ApiError(400, { error: 'password_common_or_breached' }))
    mount(<ResetPasswordPage />, '/reset-password?token=abc')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre( \*)?$/), 'password')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/), 'password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi sıfırla' }))
    const field = screen.getByLabelText(/^Yeni şifre( \*)?$/)
    expect(await screen.findByText(/çok yaygın veya sızdırılmış/)).toBeInTheDocument()
    expect(field).toHaveAttribute('aria-invalid', 'true')
    expect(screen.queryByText(/Beklenmeyen bir sorun/)).not.toBeInTheDocument()
    expect(screen.queryByText('Yaygın bir parola değil')).not.toBeInTheDocument()
    await userEvent.type(field, 'x')
    expect(screen.queryByText(/çok yaygın veya sızdırılmış/)).not.toBeInTheDocument()
    expect(field).not.toHaveAttribute('aria-invalid', 'true')
  })

  it('toggles reset password visibility independently per field (#688)', async () => {
    mount(<ResetPasswordPage />, '/reset-password?token=abc')
    const password = screen.getByLabelText(/^Yeni şifre( \*)?$/)
    const confirmation = screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/)
    await userEvent.type(password, 'a-long-passphrase-1')
    const toggles = screen.getAllByRole('button', { name: 'Şifreyi göster' })
    expect(toggles).toHaveLength(2)
    await userEvent.click(toggles[0]!)
    expect(password).toHaveAttribute('type', 'text')
    expect(password).toHaveValue('a-long-passphrase-1')
    expect(confirmation).toHaveAttribute('type', 'password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi gizle' }))
    expect(password).toHaveAttribute('type', 'password')
  })

  it('puts the skip link first on the reset page (#688)', async () => {
    mount(<ResetPasswordPage />, '/reset-password?token=abc')
    const main = document.querySelector('main#main')
    expect(main).toHaveAttribute('tabindex', '-1')
    await userEvent.tab()
    expect(screen.getByRole('link', { name: 'Ana içeriğe geç' })).toHaveFocus()
  })

  it('explains an expired reset link', async () => {
    apiMock.mockRejectedValue(new client.ApiError(400, { error: 'invalid_token' }))
    mount(<ResetPasswordPage />, '/reset-password?token=old')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre( \*)?$/), 'a-long-passphrase-1')
    await userEvent.type(screen.getByLabelText(/^Yeni şifre \(tekrar\)( \*)?$/), 'a-long-passphrase-1')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi sıfırla' }))
    expect(await screen.findByText(/Sıfırlama bağlantısı geçersiz veya süresi dolmuş\./)).toBeInTheDocument()
  })

  it('confirms an address only after the user presses the button', async () => {
    apiMock.mockResolvedValue(undefined)
    mount(<VerifyEmailPage />, '/verify-email?token=xyz')
    expect(apiMock).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'E-posta adresini doğrula' }))
    expect(await screen.findByText('E-posta adresiniz doğrulandı.')).toBeInTheDocument()
    expect(apiMock).toHaveBeenCalledWith('auth/email-verification/confirm', { method: 'POST', json: { token: 'xyz' } })
  })

  it('offers verification only while unverified and email recovery is available', async () => {
    apiMock.mockResolvedValue({ available: true })
    const { unmount } = mount(<EmailVerificationRow emailVerified={false} />)
    expect(await screen.findByRole('button', { name: 'Doğrulama e-postası gönder' })).toBeInTheDocument()
    unmount()
    mount(<EmailVerificationRow emailVerified />)
    expect(await screen.findByText(/E-posta adresiniz doğrulandı;/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Doğrulama e-postası gönder' })).not.toBeInTheDocument()
  })

  it('says so when the platform cannot send verification mail', async () => {
    apiMock.mockResolvedValue({ available: false })
    mount(<EmailVerificationRow emailVerified={false} />)
    expect(await screen.findByText('Bu platformda kullanılamıyor')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Doğrulama e-postası gönder' })).not.toBeInTheDocument()
  })
  it('still offers password reset and email verification below the desktop breakpoint', async () => {
    setViewportWidth(1023)
    apiMock.mockImplementation(async (path) => path === 'auth/email-recovery' ? { available: true } : undefined)
    const forgot = mount(<ForgotPasswordPage />)
    await userEvent.type(await screen.findByLabelText(/^Kullanıcı adı( \*)?$/), 'owner')
    await userEvent.click(screen.getByRole('button', { name: 'Sıfırlama bağlantısı gönder' }))
    expect(await screen.findByText(/şifre sıfırlama bağlantısı gönderildi/)).toBeInTheDocument()
    forgot.unmount()
    const reset = mount(<ResetPasswordPage />, '/reset-password?token=token')
    expect(screen.getByRole('button', { name: 'Şifreyi sıfırla' })).toBeInTheDocument()
    reset.unmount()
    const verify = mount(<VerifyEmailPage />, '/verify-email?token=token')
    await userEvent.click(screen.getByRole('button', { name: 'E-posta adresini doğrula' }))
    expect(await screen.findByText('E-posta adresiniz doğrulandı.')).toBeInTheDocument()
    verify.unmount()
    mount(<EmailVerificationRow emailVerified={false} />)
    expect(await screen.findByRole('button', { name: 'Doğrulama e-postası gönder' })).toBeInTheDocument()
  })
})
