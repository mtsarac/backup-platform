import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type * as ClientModule from '@/lib/api/client'
import { apiRequest } from '@/lib/api/client'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { AgentLogs } from './agent-logs'

vi.mock('@/lib/api/client', async (importOriginal) => {
  const original = await importOriginal<typeof ClientModule>()
  return { ...original, apiRequest: vi.fn() }
})

const entry = { id: '1', timestamp: '2026-01-01T10:00:00Z', code: 'backup.started', message: 'Yedekleme başladı', level: 'Information', agentId: 'agent-a', jobId: null, runId: null }

beforeEach(() => {
  setViewport(true)
  vi.clearAllMocks()
  vi.mocked(apiRequest).mockResolvedValue([entry])
})

function mount(search = '') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[`/tenants/tenant-a/agents/agent-a?tab=activity${search}`]}><AgentLogs tenantId="tenant-a" agentId="agent-a" /></MemoryRouter></QueryClientProvider>)
}

describe('agent logs date range', () => {
  it('restores the range from the URL as Istanbul day boundaries with an inclusive end day', async () => {
    mount('&from=2026-01-01&to=2026-01-02')
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith(expect.stringContaining('from=2025-12-31T21%3A00%3A00.000Z'), expect.anything()))
    expect(apiRequest).toHaveBeenCalledWith(expect.stringContaining('to=2026-01-02T20%3A59%3A59.999Z'), expect.anything())
    expect(screen.getByRole('button', { name: /Tarih aralığı:/ })).toBeInTheDocument()
    expect(document.querySelector('input[type="datetime-local"]')).toBeNull()
  })

  it('clears the range and restores the unfiltered list', async () => {
    const user = userEvent.setup()
    mount('&from=2026-01-01&to=2026-01-02')
    await user.click(await screen.findByRole('button', { name: /Tarih aralığı:/ }))
    await user.click(screen.getByRole('button', { name: 'Tarihi temizle' }))
    await waitFor(() => {
      const last = vi.mocked(apiRequest).mock.calls.at(-1)?.[0] as string
      expect(last).not.toContain('from=')
      expect(last).not.toContain('to=')
    })
    expect(screen.getByRole('button', { name: 'Tarih aralığı' })).toBeInTheDocument()
  })
})
