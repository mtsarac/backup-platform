import { act, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/platform/api'
import { renderPlatform } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { changeLanguage } from '@/lib/i18n/runtime'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import { PlatformRecoveryFilePage } from './platform-recovery-file-page'

vi.mock('@/features/platform/api')

beforeEach(() => {
  vi.resetAllMocks()
  act(() => changeLanguage('tr'))
})

afterEach(() => {
  vi.restoreAllMocks()
})

describe('platform recovery file page', () => {
  it('shows the statements and needs the current password before creating', async () => {
    const { container } = renderPlatform(<PlatformRecoveryFilePage />)

    expect(screen.getByRole('heading', { level: 2, name: 'Kurtarma dosyası' })).toBeInTheDocument()
    expect(screen.getByText('Dosyayı ve kodu farklı yerlerde saklayın.')).toBeInTheDocument()
    expect(screen.getByText('Yeni dosya ve kod eski ve yeni tüm yedekleri açar.')).toBeInTheDocument()
    expect(screen.getByText('Eski dosya eski koduyla çalışmaya devam eder.')).toBeInTheDocument()
    expect(container.querySelectorAll('[data-slot="card"]')).toHaveLength(1)
    const button = screen.getByRole('button', { name: 'Kurtarma dosyasını oluştur' })
    expect(button).toBeDisabled()
    await userEvent.type(screen.getByLabelText(/Mevcut şifreniz/), 'secret-pass')
    expect(button).toBeEnabled()
    expect(await axeViolations(container)).toEqual([])
  })

  it('creates the file, shows the code once and downloads the encrypted PEM', async () => {
    const handover = { file: '-----BEGIN ENCRYPTED PRIVATE KEY-----\nabc\n-----END ENCRYPTED PRIVATE KEY-----\n', code: 'ABCD-EFGH-JKLM-NPQR-STUV-WXYZ-2345-6789', keyId: 'a'.repeat(32), created: true }
    vi.mocked(api.issueRecoveryFile).mockResolvedValue(handover)
    const originalCreate = URL.createObjectURL
    const originalRevoke = URL.revokeObjectURL
    const createObjectURL = vi.fn(() => 'blob:recovery')
    const revokeObjectURL = vi.fn()
    Object.assign(URL, { createObjectURL, revokeObjectURL })
    const downloads: string[] = []
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { downloads.push(this.download) })
    try {
      const { client, unmount } = renderPlatform(<PlatformRecoveryFilePage />)
      const user = userEvent.setup()

      await user.type(screen.getByLabelText(/Mevcut şifreniz/), 'secret-pass')
      await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını oluştur' }))

      await waitFor(() => expect(api.issueRecoveryFile).toHaveBeenCalledWith('secret-pass'))
      expect(await screen.findByText('Kurtarma dosyası oluşturuldu.')).toBeInTheDocument()
      expect(screen.getByText(handover.code)).toBeInTheDocument()
      expect(screen.getByLabelText(/Mevcut şifreniz/)).toHaveValue('')
      await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını indir' }))
      expect(createObjectURL).toHaveBeenCalledWith(expect.any(Blob))
      expect(downloads).toEqual(['backup-recovery-file.pem'])
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:recovery')
      unmount()
      expect(client.getMutationCache().getAll()).toHaveLength(0)
      expect(client.getQueryCache().getAll()).toHaveLength(0)
    } finally {
      URL.createObjectURL = originalCreate
      URL.revokeObjectURL = originalRevoke
    }
  })

  it('maps a wrong password and blocks duplicate submission while pending', async () => {
    let reject: (error: unknown) => void = () => undefined
    vi.mocked(api.issueRecoveryFile).mockReturnValue(new Promise((_, fail) => { reject = fail }))
    renderPlatform(<PlatformRecoveryFilePage />)
    const user = userEvent.setup()

    await user.type(screen.getByLabelText(/Mevcut şifreniz/), 'wrong-pass')
    await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını oluştur' }))
    const pending = screen.getByRole('button', { name: 'Oluşturuluyor…' })
    expect(pending).toBeDisabled()
    await user.click(pending)
    expect(api.issueRecoveryFile).toHaveBeenCalledTimes(1)
    await act(async () => reject(new ApiError(400, { error: 'current_password_incorrect' })))

    expect(await screen.findByText('Mevcut şifreniz hatalı.')).toBeInTheDocument()
  })

  it('explains an unreadable recovery key in Turkish and English', async () => {
    vi.mocked(api.issueRecoveryFile).mockRejectedValue(new ApiError(503, { error: 'platform_recovery_unavailable' }))
    renderPlatform(<PlatformRecoveryFilePage />)
    const user = userEvent.setup()

    await user.type(screen.getByLabelText(/Mevcut şifreniz/), 'secret-pass')
    await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını oluştur' }))
    expect(await screen.findByText('Platform kurtarma anahtarı okunamıyor; şu anda yeni bir kurtarma dosyası oluşturulamaz.')).toBeInTheDocument()
    act(() => changeLanguage('en'))
    expect(screen.getByText('The platform recovery key cannot be read; a new recovery file cannot be created right now.')).toBeInTheDocument()
  })

  it('titles a renewal and keeps one topic in Turkish and English', async () => {
    vi.mocked(api.issueRecoveryFile).mockResolvedValue({ file: 'encrypted', code: 'WXYZ-2345-6789-ABCD-EFGH-JKLM-NPQR-STUV', keyId: 'b'.repeat(32), created: false })
    renderPlatform(<PlatformRecoveryFilePage />)
    const user = userEvent.setup()

    await user.type(screen.getByLabelText(/Mevcut şifreniz/), 'secret-pass')
    await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını oluştur' }))
    expect(await screen.findByText('Kurtarma dosyası yenilendi.')).toBeInTheDocument()
    act(() => changeLanguage('en'))
    expect(screen.getByText('Keep the file and the code in different places.')).toBeInTheDocument()
    expect(screen.getByText('The new file and code open all backups, old and new.')).toBeInTheDocument()
    expect(screen.getByText('An old file with its old code still works.')).toBeInTheDocument()
    expect(screen.getAllByRole('heading', { level: 2 })).toHaveLength(1)
  })

  it('is view only below 1024 px and sends no request', () => {
    setViewport(false)
    renderPlatform(<PlatformRecoveryFilePage />)

    expect(screen.getByText('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')).toBeInTheDocument()
    expect(screen.queryByLabelText(/Mevcut şifreniz/)).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Kurtarma dosyası/ })).not.toBeInTheDocument()
    expect(api.issueRecoveryFile).not.toHaveBeenCalled()
  })
})
