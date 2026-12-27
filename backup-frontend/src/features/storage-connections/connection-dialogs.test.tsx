import { screen } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { getAgents } from '@/features/agents/api'
import type { Agent } from '@/features/agents/types'
import { EditConnectionDialog } from './connection-dialogs'
import { makeConnection, tenantAdminPermissions } from './test-fixtures'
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

it.each([
  ['offline', agent('offline', []), 'Bu yedekleme bilgisayarı çevrimdışı. Disk ve klasör seçmek için bilgisayarı çevrimiçi yapın.'],
  ['outdated', agent('online', []), 'Bu bilgisayardaki yedekleme programı klasör seçmek için çok eski. Programı güncelleyin.'],
])('shows the stored folder path as read-only text for an %s computer', async (_name, current, notice) => {
  vi.mocked(getAgents).mockResolvedValue([current])
  const { container } = mount()
  expect(await screen.findByText(notice)).toBeVisible()
  const path = await screen.findByText('/srv/backups')
  expect(path.tagName).toBe('CODE')
  expect(screen.queryByRole('textbox', { name: /Disk adı/ })).not.toBeInTheDocument()
  expect(await axeViolations(container)).toEqual([])
})
