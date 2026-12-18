import { screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/storage-connections/api'
import { makeConnection, makeProvider } from '@/features/storage-connections/test-fixtures'
import type { ProviderDescriptor } from '@/features/storage-connections/types'
import { StorageConnectionDialog } from './storage-connection-dialog'

const google = vi.hoisted(() => ({
  start: vi.fn(),
  outcome: { status: 'idle' } as { status: 'idle' | 'waiting' | 'incomplete' | 'connected'; account?: unknown },
}))

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage-connections/use-google-oauth', () => ({
  useGoogleOAuth: () => ({ start: google.start, connect: { error: null }, outcome: google.outcome }),
}))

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

beforeEach(() => {
  vi.resetAllMocks()
  google.outcome = { status: 'idle' }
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

  it('closes without creating anything when cancelled', async () => {
    const { onClose } = mount('sftp')
    await screen.findByLabelText('Sunucu adresi')
    await userEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(onClose).toHaveBeenCalled()
    expect(api.createTenantConnection).not.toHaveBeenCalled()
  })

  it('returns a Google Drive destination once authorization completes', async () => {
    const connection = makeConnection({ id: 'conn-drive', providerType: 'google-drive' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    google.outcome = { status: 'connected', account: connection }
    const { onCreated } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(connection))
    expect(google.start).toHaveBeenCalledWith(connection)
  })

  it('reports an unfinished authorization and lets the user retry it', async () => {
    const connection = makeConnection({ id: 'conn-drive', providerType: 'google-drive' })
    vi.mocked(api.createTenantConnection).mockResolvedValue(connection)
    google.outcome = { status: 'incomplete' }
    const { onCreated } = mount('google-drive')
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet ve Google ile bağlan' }))
    expect(await screen.findByText('Google yetkilendirmesi tamamlanmadı')).toBeInTheDocument()
    expect(onCreated).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Google ile yeniden bağlan' }))
    expect(google.start).toHaveBeenCalledTimes(2)
  })
})
