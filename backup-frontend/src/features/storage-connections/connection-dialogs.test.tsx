import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { getAgents } from '@/features/agents/api'
import type { Agent } from '@/features/agents/types'
import { EditConnectionDialog } from './connection-dialogs'
import { makeConnection, tenantAdminPermissions } from './test-fixtures'
import type { ConfigField } from './types'
import type { ConnectionOps } from './hooks'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/agents/api')

const configFields = [
  { name: 'agentId', label: 'Bilgisayar', kind: 'Text' as const, required: false, maxLength: 100 },
  { name: 'volume', label: 'Disk adı (agent\'ta tanımlı)', kind: 'Text' as const, required: true, maxLength: 100 },
]
const connection = makeConnection({
  providerType: 'local', configuration: { agentId: 'agent-a', volume: '/srv/backups' },
  permissions: { ...tenantAdminPermissions },
})
const agent = (connectivity: string, capabilities: { identifier: string; support: string }[]) =>
  ({ agentId: 'agent-a', hostName: 'ofis-pc', platform: 'linux', connectivity, capabilities }) as unknown as Agent
const ops = { update: { isPending: false, mutate: vi.fn(), error: null, reset: vi.fn() } } as unknown as ConnectionOps
function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><EditConnectionDialog connection={connection} configFields={configFields} ops={ops} onClose={vi.fn()} /></QueryClientProvider>)
}

beforeEach(() => { vi.mocked(getAgents).mockResolvedValue([]) })

it('shows the stored folder path as read-only text for an offline computer', async () => {
  vi.mocked(getAgents).mockResolvedValue([agent('offline', [])])
  const { container } = mount()
  expect(await screen.findByText('Bu yedekleme bilgisayarı çevrimdışı. Disk ve klasör seçmek için bilgisayarı çevrimiçi yapın.')).toBeVisible()
  const path = await screen.findByText('/srv/backups')
  expect(path.tagName).toBe('CODE')
  expect(screen.queryByRole('textbox', { name: /Disk adı/ })).not.toBeInTheDocument()
  expect(await axeViolations(container)).toEqual([])
})

const ftpFields: ConfigField[] = [
  { name: 'host', label: 'Host', kind: 'Text', required: true, maxLength: 253 },
  { name: 'port', label: 'Port', kind: 'Number', required: false, maxLength: 5 },
  { name: 'username', label: 'Username', kind: 'Text', required: true, maxLength: 128 },
  { name: 'folder', label: 'Folder', kind: 'Text', required: false, maxLength: 512 },
  { name: 'encryption', label: 'Encryption (FTPS or none)', kind: 'Text', required: true, maxLength: 16 },
  { name: 'certificateFingerprint', label: 'Certificate fingerprint (SHA256)', kind: 'Text', required: false, maxLength: 64 },
]
const ftpConnection = makeConnection({
  id: 'conn-ftp', name: 'FTP (ftp.example)', providerType: 'ftp', providerDisplayName: 'FTP / FTPS',
  configuration: { host: 'ftp.example', port: '21', username: 'backup', folder: '/backup-platform', encryption: 'ftps', certificateFingerprint: 'SHA256:AbCd' },
  permissions: { ...tenantAdminPermissions },
})
function mountFtp(update = vi.fn()) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const ftpOps = { update: { isPending: false, mutate: update, error: null, reset: vi.fn() } } as unknown as ConnectionOps
  render(<QueryClientProvider client={client}><EditConnectionDialog connection={ftpConnection} configFields={ftpFields} ops={ftpOps} onClose={vi.fn()} /></QueryClientProvider>)
  return update
}

it('warns when editing an FTP connection switches it to plain FTP', async () => {
  const user = userEvent.setup()
  mountFtp()
  expect(screen.queryByText(/Düz FTP parola ve yedek verisini şifrelemeden gönderir/)).not.toBeInTheDocument()
  await user.click(screen.getByLabelText('Şifreleme'))
  await user.click(await screen.findByRole('option', { name: 'Düz FTP (şifresiz)' }))
  expect(screen.getByText(/Düz FTP parola ve yedek verisini şifrelemeden gönderir/)).toBeInTheDocument()
})

it('drops the hidden certificate fingerprint when editing an FTP connection to plain FTP', async () => {
  const user = userEvent.setup()
  const update = mountFtp()
  await user.click(screen.getByLabelText('Şifreleme'))
  await user.click(await screen.findByRole('option', { name: 'Düz FTP (şifresiz)' }))
  await user.click(screen.getByRole('button', { name: 'Kaydet' }))
  const request = vi.mocked(update).mock.calls[0]![0] as { input: { configuration: Record<string, string> } }
  expect(request.input.configuration).toEqual({ host: 'ftp.example', port: '21', username: 'backup', folder: '/backup-platform', encryption: 'none' })
})
