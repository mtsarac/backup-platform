import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { getBandwidthProfiles, getUploadBandwidth, setUploadBandwidth } from './api'
import { BandwidthLimitSection } from './bandwidth-limit-section'

vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { userId: 'u1' } }) }))
vi.mock('./api')
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' } }) }))

const limits = {
  minimumBytesPerSecond: 16_000, maximumBytesPerSecond: 100_000_000_000,
  tenant: { bytesPerSecond: null, profileId: null },
  agents: [{ agentId: 'agent-a', bytesPerSecond: 1_250_000, profileId: null }],
  jobs: [{ jobId: 'job-a', bytesPerSecond: 16_000, profileId: 'p1' }],
}

function mount(target: { scope: 'agent' | 'job'; id: string }, name: string) {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><MemoryRouter><BandwidthLimitSection target={target} name={name} /></MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getUploadBandwidth).mockResolvedValue(limits)
  vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p1', name: 'Gece', timeZoneId: 'Europe/Istanbul', windows: [] }])
  vi.mocked(setUploadBandwidth).mockResolvedValue({ scope: 'job', scopeId: 'job-a', bytesPerSecond: null })
})

describe('bandwidth limit section on detail pages', () => {
  it('shows the computer limit and edits it from the computer page section', async () => {
    mount({ scope: 'agent', id: 'agent-a' }, 'SQL-01')
    expect(await screen.findByText('10 Mbit/sn')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Düzenle.*SQL-01/ }))
    expect(await screen.findByRole('dialog')).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows the job limit with its assigned profile name', async () => {
    mount({ scope: 'job', id: 'job-a' }, 'Günlük ERP')
    expect(await screen.findByText('0,128 Mbit/sn')).toBeInTheDocument()
    expect(screen.getByText(/Atanan profil: Gece/)).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })
})
