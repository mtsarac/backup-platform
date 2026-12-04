import { expect, it, vi } from 'vitest'
import { screen, within } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { apiRequest } from '@/lib/api/client'
import { AgentLogs } from './agent-logs'

vi.mock('@/lib/api/client', () => ({ apiRequest: vi.fn(), tenantPath: (tenantId: string, path: string) => `tenants/${tenantId}/${path}` }))

it.each([true, false])('shows job log data and actions at large=%s', async (large) => {
  setViewport(large)
  vi.mocked(apiRequest).mockResolvedValue([{ id: 'log-1', timestamp: '2026-01-01T00:00:00Z', code: 'backup.stage_failed', message: 'Backup stage failed', level: 'Warning', agentId: 'a', jobId: 'j', runId: null }])
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><AgentLogs tenantId="t" jobId="j" /></QueryClientProvider>)
  const region = within(screen.getByRole('region', { name: 'Bilgisayar günlükleri' }))
  expect(await region.findByText('Backup stage failed')).toBeVisible()
  expect(region.getByText('Uyarı', { selector: 'span' })).toBeVisible()
  expect(region.getByText('backup')).toBeVisible()
  expect(region.getByRole(large ? 'table' : 'list', { name: 'Bilgisayar günlükleri' })).toBeVisible()
  expect(region.getByRole('button', { name: 'İndir' })).toBeEnabled()
  expect(apiRequest).toHaveBeenCalledWith('tenants/t/agent-logs?jobId=j', expect.anything())
})
