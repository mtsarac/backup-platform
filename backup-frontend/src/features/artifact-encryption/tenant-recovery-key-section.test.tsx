import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { renderPlatform } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import * as api from './api'
import { RECOVERY_PRIVATE_KEY_FILE, RecoveryKeyCryptoUnavailableError } from './recovery-key'
import * as recovery from './recovery-key'
import { makeTenantEncryption } from './test-fixtures'
import { RecoveryKeyManager, TenantKeysSection } from './tenant-recovery-key-section'

vi.mock('./api')
vi.mock('./recovery-key', async importOriginal => {
  const original = await importOriginal<typeof recovery>()
  return { ...original, generateRecoveryKeyPair: vi.fn(), downloadPrivateKey: vi.fn(), keyIdFromPrivatePem: vi.fn() }
})

const publicPem = '-----BEGIN PUBLIC KEY-----\ndGVzdC1wdWJsaWMta2V5\n-----END PUBLIC KEY-----'
const privatePem = 'private-key-material'
const registeredKeyId = 'e'.repeat(32)
const mount = (encryption = makeTenantEncryption()) =>
  renderPlatform(<TenantKeysSection tenantId="tenant-a" tenantName="Acme" encryption={encryption} />)
const configured = () => makeTenantEncryption({ tenantRecovery: { keyId: registeredKeyId, keyVersion: 1, createdAt: '2026-10-19T10:00:00Z' } })

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(recovery.generateRecoveryKeyPair).mockResolvedValue({ pair: { publicPem, keyId: 'c'.repeat(32) }, privatePem })
  vi.mocked(recovery.downloadPrivateKey).mockResolvedValue(true)
  vi.mocked(recovery.keyIdFromPrivatePem).mockResolvedValue(registeredKeyId)
})

describe('tenant recovery key', () => {
  it('explains what the key protects and what loss means before any action', () => {
    mount()
    expect(screen.getByText(/Kurtarma anahtarı, şifreli yedeklerinizi/)).toBeInTheDocument()
    expect(screen.getByText(/kaybederseniz.*kimse geri getiremez/)).toBeInTheDocument()
    expect(screen.getByText('Kendi kurtarma anahtarınız yok.')).toBeInTheDocument()
  })

  it('shows a calm status when the tenant has its own recovery key', () => {
    mount(configured())
    expect(screen.getByText('Kurtarma anahtarınız eklenmiş.')).toBeInTheDocument()
    expect(screen.queryByText('Kendi kurtarma anahtarınız yok.')).not.toBeInTheDocument()
  })

  it('counts a second generated key as unsaved after a first save', async () => {
    vi.mocked(api.setTenantRecoveryKey).mockResolvedValue({ keyId: registeredKeyId, keyVersion: 1, createdAt: '2026-10-19T10:00:00Z' } as never)
    const onDirtyChange = vi.fn()
    renderPlatform(<RecoveryKeyManager tenantId="tenant-a" tenantName="Acme" encryption={makeTenantEncryption()} onDirtyChange={onDirtyChange} />)
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))
    fireEvent.click(await screen.findByRole('checkbox'))
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarını etkinleştir' }))
    await screen.findByText(/Kurtarma anahtarınız kaydedildi/)
    fireEvent.click(screen.getByRole('button', { name: /anahtar(ı)? oluştur$/i }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))
    await screen.findByRole('checkbox')
    await waitFor(() => expect(onDirtyChange).toHaveBeenLastCalledWith(true))
  })

  it('creates and downloads a key pair in the browser', async () => {
    mount()
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))

    await waitFor(() => expect(recovery.generateRecoveryKeyPair).toHaveBeenCalledOnce())
    await waitFor(() => expect(recovery.downloadPrivateKey).toHaveBeenCalledWith(privatePem))
    expect(await screen.findByText(new RegExp(RECOVERY_PRIVATE_KEY_FILE.replace('.', '\\.')))).toBeInTheDocument()
  })

  it('leaves the key unactivated when generation fails', async () => {
    vi.mocked(recovery.generateRecoveryKeyPair).mockRejectedValue(new Error('generation failed'))
    mount()
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))

    expect(await screen.findByText(/Anahtar oluşturulamadı./)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kurtarma anahtarını etkinleştir' })).not.toBeInTheDocument()
    expect(api.setTenantRecoveryKey).not.toHaveBeenCalled()
  })

  it('gives an actionable message when browser crypto is unavailable', async () => {
    vi.mocked(recovery.generateRecoveryKeyPair).mockRejectedValue(new RecoveryKeyCryptoUnavailableError())
    mount()
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))

    expect(await screen.findByText(/Tarayıcınız güvenli anahtar oluşturmayı desteklemiyor/)).toBeInTheDocument()
    expect(screen.getByText(/Gelişmiş bölümünden genel anahtarınızı yükleyin/)).toBeInTheDocument()
    expect(api.setTenantRecoveryKey).not.toHaveBeenCalled()
  })

  it('leaves the key unactivated when the download is cancelled', async () => {
    vi.mocked(recovery.downloadPrivateKey).mockResolvedValue(false)
    mount()
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))

    expect(await screen.findByText(/Özel anahtar indirilmedi./)).toBeInTheDocument()
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kurtarma anahtarını etkinleştir' })).not.toBeInTheDocument()
    expect(api.setTenantRecoveryKey).not.toHaveBeenCalled()
  })

  it('requires the safekeeping confirmation and sends only the public key', async () => {
    vi.mocked(api.setTenantRecoveryKey).mockResolvedValue(configured())
    mount()
    fireEvent.click(screen.getByRole('button', { name: 'Kurtarma anahtarı oluştur' }))
    fireEvent.click(screen.getByRole('button', { name: 'Anahtar çiftini oluştur ve indir' }))
    const activate = await screen.findByRole('button', { name: 'Kurtarma anahtarını etkinleştir' })
    expect(activate).toBeDisabled()

    fireEvent.click(screen.getByRole('checkbox'))
    expect(activate).toBeEnabled()
    fireEvent.click(activate)

    await waitFor(() => expect(api.setTenantRecoveryKey).toHaveBeenCalledWith('tenant-a', publicPem))
    expect(JSON.stringify(vi.mocked(api.setTenantRecoveryKey).mock.calls)).not.toContain(privatePem)
    expect(await screen.findByText(/Kurtarma anahtarınız kaydedildi/)).toBeInTheDocument()
  })

  it('tests the downloaded private key against the registered public key', async () => {
    mount(configured())
    const input = screen.getByLabelText('İndirdiğiniz özel anahtar dosyası')
    fireEvent.change(input, { target: { files: [new File(['downloaded pem'], 'recovery.pem')] } })
    expect(await screen.findByText(/Özel anahtarınız kayıtlı genel anahtarla eşleşiyor/)).toBeInTheDocument()
    expect(recovery.keyIdFromPrivatePem).toHaveBeenCalledWith('downloaded pem')

    vi.mocked(recovery.keyIdFromPrivatePem).mockResolvedValue('f'.repeat(32))
    fireEvent.change(input, { target: { files: [new File(['another pem'], 'other.pem')] } })
    expect(await screen.findByText(/Bu dosya kayıtlı kurtarma anahtarıyla eşleşmiyor/)).toBeInTheDocument()
  })

  it('reports an unreadable private key file without failing the page', async () => {
    vi.mocked(recovery.keyIdFromPrivatePem).mockRejectedValue(new Error('invalid_pem'))
    mount(configured())
    fireEvent.change(screen.getByLabelText('İndirdiğiniz özel anahtar dosyası'), { target: { files: [new File(['nope'], 'nope.pem')] } })
    expect(await screen.findByText(/Dosya okunamadı/)).toBeInTheDocument()
  })
})

describe('advanced public key entry', () => {
  it('saves only the public key and clears the form after success', async () => {
    vi.mocked(api.setTenantRecoveryKey).mockResolvedValue(makeTenantEncryption())
    mount()
    fireEvent.click(screen.getByText('Gelişmiş'))
    const field = screen.getByRole('textbox', { name: 'Genel anahtar (PEM)' })
    fireEvent.change(field, { target: { value: publicPem } })
    fireEvent.click(screen.getByRole('button', { name: 'Anahtarı kaydet' }))
    await waitFor(() => expect(api.setTenantRecoveryKey).toHaveBeenCalledWith('tenant-a', publicPem))
    await waitFor(() => expect(field).toHaveValue(''))
  })

  it('rejects accidental private key entry before any API call with accessible feedback', () => {
    mount()
    fireEvent.click(screen.getByText('Gelişmiş'))
    const field = screen.getByRole('textbox', { name: 'Genel anahtar (PEM)' })
    fireEvent.change(field, { target: { value: 'accidental PRIVATE KEY input' } })
    fireEvent.click(screen.getByRole('button', { name: 'Anahtarı kaydet' }))
    expect(api.setTenantRecoveryKey).not.toHaveBeenCalled()
    expect(field).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByText(/Özel anahtar kabul edilmez/)).toBeInTheDocument()
    expect(field).toHaveValue('')
  })

  it('keeps a server validation error visible and removes only after confirmation', async () => {
    vi.mocked(api.setTenantRecoveryKey).mockRejectedValue(new ApiError(400, { error: 'invalid_recovery_key', code: 'too_weak' }))
    vi.mocked(api.removeTenantRecoveryKey).mockResolvedValue(undefined)
    mount(makeTenantEncryption({ tenantRecovery: { keyId: 'c'.repeat(32), keyVersion: 2, createdAt: '2026-10-19T10:00:00Z' } }))
    fireEvent.click(screen.getByText('Gelişmiş'))
    fireEvent.change(screen.getByRole('textbox', { name: 'Genel anahtar (PEM)' }), { target: { value: publicPem } })
    fireEvent.click(screen.getByRole('button', { name: 'Anahtarı değiştir' }))
    await waitFor(() => expect(api.setTenantRecoveryKey).toHaveBeenCalled())
    expect(await screen.findByRole('alert')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Anahtarı kaldır' }))
    expect(api.removeTenantRecoveryKey).not.toHaveBeenCalled()
    const dialog = within(await screen.findByRole('alertdialog'))
    expect(dialog.getByRole('button', { name: 'Kaldır' })).toBeDisabled()
    fireEvent.change(dialog.getByRole('textbox'), { target: { value: 'Acme' } })
    fireEvent.click(dialog.getByRole('button', { name: 'Kaldır' }))
    await waitFor(() => expect(api.removeTenantRecoveryKey).toHaveBeenCalledWith('tenant-a'))
  })
})

describe('tenant recovery key on shared patterns', () => {
  it('has no axe violations with the advanced form open', async () => {
    const { container } = mount()
    fireEvent.click(screen.getByText('Gelişmiş'))
    await screen.findByLabelText('Genel anahtar (PEM)')
    expect(await axeViolations(container)).toEqual([])
  })

  it('is view only on small screens: no create, change or remove action', () => {
    setViewport(false)
    mount(configured())
    expect(screen.getByText('Kurtarma anahtarınız eklenmiş.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Anahtarı kaldır|Kurtarma anahtarı oluştur|Anahtarı değiştir|Kurtarma anahtarını etkinleştir/ })).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Genel anahtar (PEM)')).not.toBeInTheDocument()
  })
})
