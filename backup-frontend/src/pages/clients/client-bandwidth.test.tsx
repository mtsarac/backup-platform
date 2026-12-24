import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { render } from '@/test/render'
import type * as client from '@/lib/api/client'
import { ClientDetailPage } from './client-detail-page'

const api = vi.hoisted(() => vi.fn())
vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof client>(), apiRequest: api }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Test' } }) }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { userId: 'u1' } }) }))

const empty = '00000000-0000-0000-0000-000000000000'

beforeEach(() => {
  api.mockImplementation(async (path: string, options?: { method?: string }) => {
    if (options?.method === 'PUT') return {}
    if (path.endsWith('/upload-bandwidth')) return { minimumBytesPerSecond: 1000, maximumBytesPerSecond: 1_000_000_000, tenant: { bytesPerSecond: null, profileId: null }, agents: [{ agentId: 'agent-a', bytesPerSecond: 1_250_000, profileId: empty }], jobs: [] }
    if (path.endsWith('/bandwidth-profiles')) return [{ id: 'p1', name: 'Gece', timeZoneId: 'Europe/Istanbul', windows: [] }]
    return { agentId: 'agent-a', hostName: 'SQL-01', platform: 'Windows', status: 'Active', connectivity: 'online', capabilities: [] }
  })
})

describe('upload limit on the computer page', () => {
  it('assigns a profile when the server marks no profile with the empty id', async () => {
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><MemoryRouter initialEntries={['/tenants/tenant-a/agents/agent-a']}><Routes><Route path="/tenants/:tenantId/agents/:id" element={<ClientDetailPage />} /></Routes></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByText('10 Mbit/sn')).toBeInTheDocument()
    expect(screen.queryByText(/Atanan profil/)).not.toBeInTheDocument()
    await userEvent.click(await screen.findByRole('button', { name: 'Profil ata' }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.selectOptions(await within(dialog).findByRole('combobox'), 'p1')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api).toHaveBeenCalledWith('tenants/tenant-a/upload-bandwidth/agents/agent-a/profile', { method: 'PUT', json: { profileId: 'p1' } }))
  })
})
