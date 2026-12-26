import { fireEvent, screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/storage-connections/api'
import { makeConnection, makeProvider } from '@/features/storage-connections/test-fixtures'
import type { ProviderDescriptor } from '@/features/storage-connections/types'
import { ApiError } from '@/lib/api/client'
import { StorageConnectionDialog } from './storage-connection-dialog'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/storage-connections/api')

const sftpProvider: ProviderDescriptor = makeProvider({
  providerType: 'sftp', displayName: 'SFTP', topology: 'BackendRelayed', executionLocation: 'Backend', tenantCreatable: true, testMode: 'BackendRoundTrip',
  configFields: [{ name: 'host', label: 'Sunucu adresi', kind: 'Text', required: true, maxLength: 255 }],
  secretFields: [{ name: 'password', label: 'Parola', required: true }],
})
const googleProvider: ProviderDescriptor = makeProvider({
  providerType: 'google-drive', displayName: 'Google Drive', topology: 'BackendRelayed', executionLocation: 'Backend', tenantCreatable: true, testMode: 'BackendRoundTrip',
  configFields: [], secretFields: [],
})

function mount(providerType: string, onCreated = vi.fn()) {
  const onClose = vi.fn()
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  render(<QueryClientProvider client={client}><StorageConnectionDialog providerType={providerType} onClose={onClose} onCreated={onCreated} /></QueryClientProvider>)
  return { onCreated, onClose }
}

const passed = (connection: ReturnType<typeof makeConnection>, status: 'Succeeded' | 'Failed' = 'Succeeded') =>
  ({ connection, test: { status, code: status === 'Failed' ? 'authentication_failed' : 'ok', message: '', testedAt: '2026-10-06T10:00:00Z', durationMs: 12 } })

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.testTenantConnection).mockImplementation(async () => passed(makeConnection()))
  vi.mocked(api.getGoogleDriveAuthorizeUrl).mockResolvedValue({ authorizationUrl: 'https://accounts.google.com/o/oauth2/auth' })
  vi.mocked(api.getTenantProviders).mockResolvedValue({ items: [sftpProvider, googleProvider] })
  vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [] })
})

describe('StorageConnectionDialog', () => {
  it('creates an SFTP connection with the entered values and returns it', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp', name: 'SFTP (sftp.example.com)' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'gizli-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(api.createTenantConnection).toHaveBeenCalledWith('tenant-a', {
      providerType: 'sftp', name: 'SFTP (sftp.example.com)', configuration: { host: 'sftp.example.com' }, secret: { password: 'gizli-parola' },
    }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
  })

  it('keeps the form and its input when creation fails, then retries', async () => {
    const connection = makeConnection({ id: 'conn-sftp' })
    vi.mocked(api.createTenantConnection).mockRejectedValueOnce(new Error('Sunucuya ulaşılamadı')).mockResolvedValueOnce(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'gizli-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    expect(await screen.findByText('Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.')).toBeInTheDocument()
    expect(screen.getByLabelText('Sunucu adresi')).toHaveValue('sftp.example.com')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
    expect(api.createTenantConnection).toHaveBeenCalledTimes(2)
  })

  it('keeps a refused connection open, fixes the saved one and returns it only after a passing test', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp', name: 'SFTP (sftp.example.com)' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(connection, 'Failed')).mockResolvedValueOnce(passed(connection))
    vi.mocked(api.updateTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.setTenantConnectionSecret).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'yanlis-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    expect(await screen.findByText('Test başarısız')).toBeInTheDocument()
    expect(onCreated).not.toHaveBeenCalled()
    expect(screen.getByLabelText('Sunucu adresi')).toHaveValue('sftp.example.com')
    expect(screen.getByLabelText('Parola')).toHaveValue('')
    await userEvent.type(screen.getByLabelText('Parola'), 'dogru-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
    expect(api.createTenantConnection).toHaveBeenCalledTimes(1)
    expect(vi.mocked(api.setTenantConnectionSecret).mock.calls[0]).toEqual(expect.arrayContaining(['tenant-a', 'conn-sftp']))
    expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }, history.state])).not.toContain('parola')
  })

  it('marks the invalid field after a failed retest update', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp', name: 'SFTP (sftp.example.com)' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(connection, 'Failed')).mockResolvedValue(passed(connection))
    vi.mocked(api.updateTenantConnection).mockRejectedValueOnce(new ApiError(400, { field: 'configuration.host', code: 'invalid_value' })).mockResolvedValue(connection)
    vi.mocked(api.setTenantConnectionSecret).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await screen.findByText('Test başarısız')
    await userEvent.type(screen.getByLabelText('Parola'), 'yeni-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(screen.getByLabelText('Sunucu adresi')).toHaveAttribute('aria-invalid', 'true'))
    expect(onCreated).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
    expect(screen.getByLabelText('Sunucu adresi')).not.toHaveAttribute('aria-invalid', 'true')
  })

  it('keeps a newly typed secret when the retest update fails', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(connection, 'Failed')).mockResolvedValueOnce(passed(connection))
    vi.mocked(api.updateTenantConnection).mockRejectedValueOnce(new ApiError(400, { field: 'name', code: 'invalid_value' })).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await screen.findByText('Test başarısız')
    await userEvent.type(screen.getByLabelText('Parola'), 'yangi-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Ad' })).toBeInTheDocument())
    expect(screen.getByLabelText('Parola')).toHaveValue('yangi-parola')
    expect(api.setTenantConnectionSecret).not.toHaveBeenCalled()
    expect(onCreated).not.toHaveBeenCalled()
  })

  it('clears a stale secret error when retesting with saved credentials', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(connection, 'Failed')).mockResolvedValue(passed(connection))
    vi.mocked(api.updateTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.setTenantConnectionSecret).mockRejectedValueOnce(new Error('Gizli anahtar kaydedilemedi')).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await screen.findByText('Test başarısız')
    await userEvent.type(screen.getByLabelText('Parola'), 'yeni-parola')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    expect(await screen.findByText('Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.')).toBeInTheDocument()
    await userEvent.clear(screen.getByLabelText('Parola'))
    expect(api.setTenantConnectionSecret).toHaveBeenCalledTimes(1)
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
  })

  it('retests a saved connection without asking for the secret again', async () => {
    const connection = makeConnection({ id: 'conn-sftp', providerType: 'sftp' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(connection, 'Failed')).mockResolvedValueOnce(passed(connection))
    vi.mocked(api.updateTenantConnection).mockResolvedValue(connection)
    const { onCreated } = mount('sftp')
    await userEvent.type(await screen.findByLabelText('Sunucu adresi'), 'sftp.example.com')
    await userEvent.type(screen.getByLabelText('Parola'), 'parola')
    await userEvent.click(screen.getByRole('button', { name: 'Bağlantıyı ekle' }))
    await screen.findByText('Test başarısız')
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet ve yeniden test et' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
    expect(api.setTenantConnectionSecret).not.toHaveBeenCalled()
  })

  it('closes without creating anything when cancelled', async () => {
    const { onClose } = mount('sftp')
    await screen.findByLabelText('Sunucu adresi')
    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(onClose).toHaveBeenCalled()
    expect(api.createTenantConnection).not.toHaveBeenCalled()
  })

  it('offers a retry when the provider catalog cannot be loaded', async () => {
    vi.mocked(api.getTenantProviders).mockRejectedValueOnce(new Error('catalog down'))
    mount('sftp')
    expect(await screen.findByText('Sağlayıcılar alınamadı')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Yeniden dene' })).toBeInTheDocument()
    expect(screen.queryByText('Bu depolama sağlayıcısı şu anda kullanılamıyor.')).not.toBeInTheDocument()
  })

  const drive = makeConnection({ id: 'conn-drive', providerType: 'google-drive', hasSecret: false, secretUpdatedAt: null })
  const popup = (closed: boolean) => vi.spyOn(window, 'open').mockReturnValue({ closed, close: vi.fn() } as unknown as Window)

  it('returns a Google Drive destination after authorization and a passing test', async () => {
    popup(false)
    vi.mocked(api.createTenantConnection).mockResolvedValue(drive)
    const authorized = { ...drive, hasSecret: true, secretUpdatedAt: '2026-10-06T11:00:00Z' }
    vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [authorized] })
    vi.mocked(api.testTenantConnection).mockResolvedValue(passed(authorized))
    const { onCreated } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(authorized), { timeout: 4000 })
    expect(api.testTenantConnection).toHaveBeenCalledWith('tenant-a', 'conn-drive')
  })

  it('stays open after a closed Google popup and lets the user retry', async () => {
    const open = popup(true)
    vi.mocked(api.createTenantConnection).mockResolvedValue(drive)
    const { onCreated, onClose } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    expect(await screen.findByText('Google yetkilendirmesi tamamlanmadı', {}, { timeout: 4000 })).toBeInTheDocument()
    expect(onCreated).not.toHaveBeenCalled()
    expect(onClose).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Google ile yeniden bağlan' }))
    await waitFor(() => expect(open).toHaveBeenCalledTimes(2))
    expect(api.createTenantConnection).toHaveBeenCalledTimes(1)
  }, 10_000)

  it('waits for a new authorization when retrying Google Drive after a failed test', async () => {
    const open = popup(false)
    const firstAuth = { ...drive, hasSecret: true, secretUpdatedAt: '2026-10-06T11:00:00Z' }
    const secondAuth = { ...drive, hasSecret: true, secretUpdatedAt: '2026-10-06T12:00:00Z' }
    vi.mocked(api.createTenantConnection).mockResolvedValue(drive)
    vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [firstAuth] })
    vi.mocked(api.testTenantConnection).mockResolvedValueOnce(passed(drive, 'Failed')).mockResolvedValue(passed(secondAuth))
    const { onCreated } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    expect(await screen.findByText('Test başarısız', {}, { timeout: 4000 })).toBeInTheDocument()
    expect(api.testTenantConnection).toHaveBeenCalledTimes(1)
    await userEvent.click(screen.getByRole('button', { name: 'Google ile yeniden bağlan' }))
    await waitFor(() => expect(open).toHaveBeenCalledTimes(2), { timeout: 4000 })
    const { promise: waitPoll, resolve: endPoll } = Promise.withResolvers<void>()
    setTimeout(endPoll, 2300)
    await waitPoll
    expect(api.testTenantConnection).toHaveBeenCalledTimes(1)
    expect(screen.queryByText('Google yetkilendirmesi tamamlanmadı')).not.toBeInTheDocument()
    vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [secondAuth] })
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(secondAuth), { timeout: 6000 })
    expect(api.testTenantConnection).toHaveBeenCalledTimes(2)
  }, 15_000)

  it('waits for a fresh authorization when retrying after a closed Google popup', async () => {
    const open = popup(false)
    const firstAuth = { ...drive, hasSecret: true, secretUpdatedAt: '2026-10-06T11:00:00Z' }
    const secondAuth = { ...drive, hasSecret: true, secretUpdatedAt: '2026-10-06T12:00:00Z' }
    vi.mocked(api.createTenantConnection).mockResolvedValue(drive)
    vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [firstAuth] })
    vi.mocked(api.testTenantConnection).mockResolvedValue(passed(secondAuth))
    const { onCreated } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(firstAuth), { timeout: 4000 })
    await userEvent.click(screen.getByRole('button', { name: 'Google ile yeniden bağlan' }))
    await waitFor(() => expect(open).toHaveBeenCalledTimes(2))
    fireEvent.click(screen.getByRole('button', { name: 'Google ile yeniden bağlan' }))
    expect(open).toHaveBeenCalledTimes(2)
    const { promise: waitPoll, resolve: endPoll } = Promise.withResolvers<void>()
    setTimeout(endPoll, 2300)
    await waitPoll
    expect(onCreated).toHaveBeenCalledTimes(1)
    expect(api.testTenantConnection).toHaveBeenCalledTimes(1)
    vi.mocked(api.getTenantConnections).mockResolvedValue({ items: [secondAuth] })
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(secondAuth), { timeout: 4000 })
    expect(api.testTenantConnection).toHaveBeenCalledTimes(2)
  }, 15_000)

  it('blocks duplicate Google authorization requests and Escape while one is pending', async () => {
    popup(false)
    vi.mocked(api.createTenantConnection).mockResolvedValue(drive)
    const { promise: pendingUrl } = Promise.withResolvers<{ authorizationUrl: string }>()
    vi.mocked(api.getGoogleDriveAuthorizeUrl).mockReturnValue(pendingUrl)
    const { onClose } = mount('google-drive')
    const button = await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' })
    await userEvent.click(button)
    await waitFor(() => expect(api.getGoogleDriveAuthorizeUrl).toHaveBeenCalledTimes(1))
    expect(button).toBeDisabled()
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
    expect(onClose).not.toHaveBeenCalled()
    await userEvent.click(button)
    expect(api.getGoogleDriveAuthorizeUrl).toHaveBeenCalledTimes(1)
    expect(api.createTenantConnection).toHaveBeenCalledTimes(1)
  })
})
