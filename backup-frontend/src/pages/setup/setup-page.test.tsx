import { act, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/setup/api'
import { renderPlatform } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { changeLanguage } from '@/lib/i18n/runtime'
import { axeViolations } from '@/test/axe'
import { SetupPage } from './setup-page'

vi.mock('@/features/setup/api', async (importOriginal) => ({
  ...await importOriginal<typeof api>(),
  startPlatformSetup: vi.fn(),
  finishPlatformSetup: vi.fn(),
}))

const started = {
  attemptId: '11111111-1111-4111-8111-111111111111',
  file: '-----BEGIN ENCRYPTED PRIVATE KEY-----\nsecret-key-material\n-----END ENCRYPTED PRIVATE KEY-----\n',
  code: 'ABCD-EFGH-JKLM-NPQR-STUV-WXYZ-2345-6789',
}
const password = 'Secret-pass-1'

beforeEach(() => {
  vi.resetAllMocks()
  act(() => changeLanguage('tr'))
})

async function fillPerson(user: ReturnType<typeof userEvent.setup>) {
  await user.type(screen.getByLabelText(/^Görünen ad/), 'Setup Admin')
  await user.type(screen.getByLabelText(/^Kullanıcı adı/), 'setup.admin')
  await user.type(screen.getByLabelText(/^E-posta adresi/), 'setup.admin@example.test')
  await user.type(screen.getByLabelText(/^Şifre( \*)?$/), password)
}

async function reachRecovery(user: ReturnType<typeof userEvent.setup>) {
  await fillPerson(user)
  await user.click(screen.getByRole('button', { name: 'İleri' }))
  await screen.findByRole('heading', { name: 'Kurtarma dosyası' })
  await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını indir' }))
  await user.click(screen.getByRole('checkbox', { name: 'Kurtarma dosyasını indirdim ve kodu kaydettim.' }))
}

function configureDownload() {
  const originalCreate = URL.createObjectURL
  const originalRevoke = URL.revokeObjectURL
  const createObjectURL = vi.fn(() => 'blob:setup')
  const revokeObjectURL = vi.fn()
  Object.assign(URL, { createObjectURL, revokeObjectURL })
  const downloads: string[] = []
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { downloads.push(this.download) })
  return {
    downloads,
    restore: () => { URL.createObjectURL = originalCreate; URL.revokeObjectURL = originalRevoke },
  }
}

describe('Setup page', () => {
  it('shows one step per view in Turkish and English', async () => {
    const { container } = renderPlatform(<SetupPage />, { path: '/setup', user: null })

    expect(screen.getByRole('heading', { level: 1, name: 'İlk kurulum' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'Yönetici hesabı' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kurtarma dosyasını indir' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kurulumu tamamla' })).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])

    act(() => { changeLanguage('en') })
    expect(screen.getByRole('heading', { level: 1, name: 'Initial setup' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'Administrator account' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Next' })).toBeInTheDocument()
  })

  it('validates required fields and the shared password rule before starting', async () => {
    renderPlatform(<SetupPage />, { path: '/setup', user: null })
    const user = userEvent.setup()

    await user.click(screen.getByRole('button', { name: 'İleri' }))

    expect(screen.getAllByText('Zorunlu bir alan boş bırakıldı.')).toHaveLength(3)
    expect(screen.getByText('Parola en az 8 karakter olmalıdır.')).toBeInTheDocument()
    expect(api.startPlatformSetup).not.toHaveBeenCalled()
  })

  it('downloads the file and requires confirmation before finishing without caching secrets', async () => {
    vi.mocked(api.startPlatformSetup).mockResolvedValue(started)
    vi.mocked(api.finishPlatformSetup).mockResolvedValue(undefined)
    const download = configureDownload()
    try {
      const { client, unmount } = renderPlatform(<SetupPage />, { path: '/setup', user: null })
      const user = userEvent.setup()
      await fillPerson(user)
      await user.click(screen.getByRole('button', { name: 'İleri' }))

      expect(await screen.findByRole('heading', { name: 'Kurtarma dosyası' })).toBeInTheDocument()
      expect(screen.getByText(started.code)).toBeInTheDocument()
      expect(await axeViolations(document.body)).toEqual([])
      const finish = screen.getByRole('button', { name: 'Kurulumu tamamla' })
      expect(finish).toBeDisabled()
      await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını indir' }))
      expect(download.downloads).toEqual(['backup-recovery-file.pem'])
      expect(finish).toBeDisabled()
      await user.click(screen.getByRole('checkbox', { name: 'Kurtarma dosyasını indirdim ve kodu kaydettim.' }))
      expect(finish).toBeEnabled()
      await user.click(finish)

      await waitFor(() => expect(api.finishPlatformSetup).toHaveBeenCalledWith({
        attemptId: started.attemptId, displayName: 'Setup Admin', loginIdentifier: 'setup.admin',
        email: 'setup.admin@example.test', password, confirmed: true,
      }))
      expect(await screen.findByTestId('location')).toHaveTextContent('/login')
      const cache = JSON.stringify([client.getQueryCache().getAll(), client.getMutationCache().getAll()])
      expect(cache).not.toContain(password)
      expect(cache).not.toContain(started.code)
      expect(cache).not.toContain('ENCRYPTED PRIVATE KEY')
      expect(client.getMutationCache().getAll()).toHaveLength(0)
      unmount()
    } finally {
      download.restore()
    }
  })

  it('returns to the first step with the server password rule message and keeps the attempt', async () => {
    vi.mocked(api.startPlatformSetup).mockResolvedValue(started)
    vi.mocked(api.finishPlatformSetup)
      .mockRejectedValueOnce(new ApiError(400, { error: 'password_common_or_breached', code: 'password_common_or_breached', field: 'password' }))
      .mockResolvedValueOnce(undefined)
    const download = configureDownload()
    try {
      renderPlatform(<SetupPage />, { path: '/setup', user: null })
      const user = userEvent.setup()
      await reachRecovery(user)
      await user.click(screen.getByRole('button', { name: 'Kurulumu tamamla' }))

      expect(await screen.findByRole('heading', { name: 'Yönetici hesabı' })).toBeInTheDocument()
      expect(screen.getByText('Bu parola çok yaygın veya sızdırılmış listelerde yer alıyor. Farklı bir parola seçin.')).toBeInTheDocument()
      await user.click(screen.getByRole('button', { name: 'İleri' }))

      expect(await screen.findByRole('heading', { name: 'Kurtarma dosyası' })).toBeInTheDocument()
      expect(screen.getByText(started.code)).toBeInTheDocument()
      expect(api.startPlatformSetup).toHaveBeenCalledTimes(1)
      await user.click(screen.getByRole('button', { name: 'Kurulumu tamamla' }))
      await waitFor(() => expect(api.finishPlatformSetup).toHaveBeenCalledTimes(2))
      expect(vi.mocked(api.finishPlatformSetup).mock.calls[1]?.[0]).toMatchObject({ attemptId: started.attemptId })
    } finally {
      download.restore()
    }
  })

  it('returns to the recovery step with the same attempt after Geri', async () => {
    vi.mocked(api.startPlatformSetup).mockResolvedValue(started)
    renderPlatform(<SetupPage />, { path: '/setup', user: null })
    const user = userEvent.setup()
    await fillPerson(user)
    await user.click(screen.getByRole('button', { name: 'İleri' }))
    await screen.findByRole('heading', { name: 'Kurtarma dosyası' })

    await user.click(screen.getByRole('button', { name: 'Geri' }))

    expect(await screen.findByRole('heading', { name: 'Yönetici hesabı' })).toBeInTheDocument()
    expect(screen.getByLabelText(/^Görünen ad/)).toHaveValue('Setup Admin')
    await user.click(screen.getByRole('button', { name: 'İleri' }))
    expect(await screen.findByRole('heading', { name: 'Kurtarma dosyası' })).toBeInTheDocument()
    expect(screen.getByText(started.code)).toBeInTheDocument()
    expect(api.startPlatformSetup).toHaveBeenCalledOnce()
  })

  it('resets an expired attempt and sends an already completed setup to sign-in', async () => {
    vi.mocked(api.startPlatformSetup).mockResolvedValue(started)
    vi.mocked(api.finishPlatformSetup).mockRejectedValueOnce(new ApiError(410, { error: 'setup_attempt_expired' }))
    const download = configureDownload()
    try {
      const { client } = renderPlatform(<SetupPage />, { path: '/setup', user: null })
      const user = userEvent.setup()
      await reachRecovery(user)
      await user.click(screen.getByRole('button', { name: 'Kurulumu tamamla' }))

      expect(await screen.findByRole('heading', { name: 'Yönetici hesabı' })).toBeInTheDocument()
      expect(screen.getByText('Kurulum oturumunun süresi doldu. Kurulumu baştan başlayın.')).toBeInTheDocument()
      vi.mocked(api.finishPlatformSetup).mockRejectedValueOnce(new ApiError(409, { error: 'setup_already_completed' }))
      await user.click(screen.getByRole('button', { name: 'İleri' }))
      await screen.findByRole('heading', { name: 'Kurtarma dosyası' })
      expect(api.startPlatformSetup).toHaveBeenCalledTimes(2)
      await user.click(screen.getByRole('button', { name: 'Kurtarma dosyasını indir' }))
      await user.click(screen.getByRole('checkbox', { name: 'Kurtarma dosyasını indirdim ve kodu kaydettim.' }))
      await user.click(screen.getByRole('button', { name: 'Kurulumu tamamla' }))

      expect(await screen.findByTestId('location')).toHaveTextContent('/login')
      expect(client.getQueryCache().find({ queryKey: api.setupStatusKey })?.state.data).toEqual({ required: false })
    } finally {
      download.restore()
    }
  })
})
