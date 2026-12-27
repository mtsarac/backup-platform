import axe from 'axe-core'
import { describe, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { fireEvent, render, screen } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { JobHistory } from './job-history'

const getHistory = vi.hoisted(() => vi.fn())
vi.mock('./api', () => ({ getJobHistory: getHistory }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))

const items = [
  { id: 'occ-1', isRun: false, at: '2026-12-24T08:00:00Z', backupType: 'Differential', result: 'SkippedOverlap', reasonCode: 'active_run', sizeBytes: null, runId: null },
  { id: 'run-1', isRun: true, at: '2026-12-24T06:00:00Z', backupType: 'Full', result: 'Succeeded', reasonCode: null, sizeBytes: 1048576, runId: 'run-1' },
]

describe('typed job history', () => {
  it('reads paged runs and occurrences from the server with type and result facets', async () => {
    getHistory.mockResolvedValue({ items, totalCount: 2, page: 1, pageSize: 4 })
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><JobHistory jobId="job-a" /></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByRole('link', { name: /2026/ })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs/run-1')
    expect(getHistory).toHaveBeenCalledWith('tenant-a', 'job-a', { page: 1, pageSize: 4 }, expect.anything())
    expect(screen.getByText('Önceki yedek sürdüğü için atlandı')).toBeInTheDocument()
    expect(screen.getByText('Atlanan zamanlama')).toBeInTheDocument()
    expect(screen.getAllByText('Yedekleme').length).toBeGreaterThan(0)
    expect(screen.getByText(/MB/)).toBeInTheDocument()
    expect(screen.getByText('Önceki yedekleme denemesi sürüyordu ve iş çakışmaları atlıyor.')).toBeInTheDocument()
    fireEvent.click(screen.getAllByRole('button', { name: 'Tür' })[0]!)
    fireEvent.click(await screen.findByRole('button', { name: 'Fark yedeği' }))
    expect(getHistory).toHaveBeenLastCalledWith('tenant-a', 'job-a', { page: 1, pageSize: 4, type: 'Differential' }, expect.anything())
  })

  it('describes a skipped occurrence from an unavailable computer in the past tense', async () => {
    getHistory.mockResolvedValue({ items: [{ ...items[0]!, result: 'MissedGraceExpired', reasonCode: 'agent_unavailable' }], totalCount: 1, page: 1, pageSize: 4 })
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><JobHistory jobId="job-a" /></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByText('Yedekleme bilgisayarı yanıt vermiyordu.')).toBeInTheDocument()
    expect(screen.queryByText(/bekleniyor/)).not.toBeInTheDocument()
  })
  it('shows the skipped-files warning badge with no accessibility violations', async () => {
    getHistory.mockResolvedValue({
      items: [{ ...items[1]!, skippedFiles: { count: 2, items: [{ path: 'a.txt', reason: 'AccessDenied' }] } }],
      totalCount: 1, page: 1, pageSize: 4
    })
    const { container } = render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><JobHistory jobId="job-a" /></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByText('Uyarılı')).toBeInTheDocument()
    expect(screen.getByText('2 dosya alınamadı')).toBeInTheDocument()
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
  })
})
