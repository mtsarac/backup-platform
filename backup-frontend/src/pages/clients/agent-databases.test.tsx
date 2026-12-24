import { screen } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { axeViolations } from '@/test/axe'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { getAgents } from '@/features/agents/api'
import { getDiscoveryAgents, getDiscoveryInstance, getDiscoveryInstances } from '@/features/discovery/api'
import { makeDatabase, makeDetail, makeInstance, makeStatus, supportedAgent } from '@/features/discovery/test-fixtures'
import { AgentDatabases } from './agent-databases'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/agents/api')
vi.mock('@/features/discovery/api')

const fresh = makeInstance({ id: 'inst-1', displayName: 'Canlı sunucu' })
const stale = makeInstance({ id: 'inst-2', displayName: 'Eski sunucu', access: 'Error' })

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter([{ path: '/', element: <AgentDatabases agentId={supportedAgent.agentId} supported /> }], { initialEntries: ['/'] })
  return render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>)
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getAgents).mockResolvedValue([supportedAgent] as never)
  vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
  vi.mocked(getDiscoveryInstances).mockResolvedValue({ items: [fresh, stale] })
  vi.mocked(getDiscoveryInstance).mockImplementation(async (_tenantId, id) => id === 'inst-2'
    ? makeDetail({ id: 'inst-2', displayName: 'Eski sunucu', access: 'Error', databasesCheckedAt: '2026-12-20T10:30:00Z', databases: [makeDatabase({ name: 'Eski-DB' })] })
    : makeDetail({ databasesCheckedAt: null, databases: [makeDatabase({ name: 'Canli-DB' })] }))
})

describe('AgentDatabases', () => {
  it('shows the last data time on one line and keeps the rows when the backend reports a stale list', async () => {
    setViewport(true)
    mount()
    expect(await screen.findByText('Eski veri. Son veri: 20 Ara 2026 10:30')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('Eski-DB')
    expect(screen.getByRole('table')).toHaveTextContent('Canli-DB')
  })

  it('says the last data time is unknown when a stale list has no source time', async () => {
    setViewport(true)
    vi.mocked(getDiscoveryInstance).mockImplementation(async (_tenantId, id) => id === 'inst-2'
      ? makeDetail({ id: 'inst-2', displayName: 'Eski sunucu', access: 'Error', databasesCheckedAt: null, databases: [makeDatabase({ name: 'Eski-DB' })] })
      : makeDetail({ databasesCheckedAt: null, databases: [makeDatabase({ name: 'Canli-DB' })] }))
    mount()
    expect(await screen.findByText('Eski veri. Son veri zamanı bilinmiyor.')).toBeInTheDocument()
  })

  it('does not show a stale line when the backend reports only fresh lists', async () => {
    setViewport(true)
    vi.mocked(getDiscoveryInstances).mockResolvedValue({ items: [fresh] })
    mount()
    expect(await screen.findByText('Canli-DB')).toBeInTheDocument()
    expect(screen.queryByText(/Eski veri/)).toBeNull()
  })

  it('shows loading separately from stale', () => {
    setViewport(true)
    vi.mocked(getDiscoveryInstances).mockImplementationOnce(() => new Promise(() => {}))
    mount()
    expect(screen.getByRole('status', { name: 'Yükleniyor' })).toBeInTheDocument()
    expect(screen.queryByText(/Eski veri/)).toBeNull()
  })

  it('shows empty separately from stale', async () => {
    setViewport(true)
    vi.mocked(getDiscoveryInstances).mockResolvedValueOnce({ items: [] })
    mount()
    expect(await screen.findByText('Bu bilgisayarda henüz veritabanı bulunamadı.')).toBeInTheDocument()
    expect(screen.queryByText(/Eski veri/)).toBeNull()
  })

  it('shows no results separately from stale rows', async () => {
    setViewport(true)
    mount()
    await screen.findByText('Eski veri. Son veri: 20 Ara 2026 10:30')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Veritabanı ara' }), 'Olmayan-DB')
    expect(await screen.findByText('Aramanızla eşleşen veritabanı yok.')).toBeInTheDocument()
    expect(screen.queryByText(/Eski veri/)).toBeNull()
  })

  it('shows an error separately from stale rows', async () => {
    setViewport(true)
    vi.mocked(getDiscoveryInstances).mockRejectedValueOnce(new Error('boom'))
    mount()
    expect(await screen.findByText('Veriler alınamadı')).toBeInTheDocument()
    expect(screen.queryByText(/Eski veri/)).toBeNull()
  })

  it('has no axe violations on a stale list', async () => {
    setViewport(true)
    mount()
    await screen.findByText('Eski veri. Son veri: 20 Ara 2026 10:30')
    expect(await axeViolations(document.body)).toEqual([])
  })
})
