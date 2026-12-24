import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { getBackups } from './api'
import { makeRun } from './test-data'
import { JobRuns } from './job-runs'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('./api')

const first = makeRun({ id: 'run-1', status: 'Succeeded', createdAt: '2026-12-20T10:00:00Z', completedAt: '2026-12-20T10:05:00Z' })
const second = makeRun({ id: 'run-2', status: 'Failed', createdAt: '2026-12-21T10:00:00Z', completedAt: '2026-12-21T10:05:00Z' })

function mount(url = '/') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter([{ path: '/', element: <JobRuns jobId="job-1" /> }], { initialEntries: [url] })
  return render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>)
}

const rowLinks = () => within(screen.getByRole('table')).getAllByRole('row').slice(1).map(row => row.textContent ?? '')

beforeEach(() => {
  vi.clearAllMocks()
  setViewport(true)
  vi.mocked(getBackups).mockResolvedValue({ items: [first, second], page: 1, pageSize: 25, totalCount: 2 })
})

it('searches runs through the server query', async () => {
  vi.mocked(getBackups).mockImplementation(async (_tenantId, filters) => filters?.search
    ? { items: [second], page: 1, pageSize: 25, totalCount: 1 }
    : { items: [first, second], page: 1, pageSize: 25, totalCount: 2 })
  mount()
  await screen.findByRole('table')
  await userEvent.type(screen.getByRole('searchbox', { name: 'Denemede ara' }), 'failed')
  await waitFor(() => expect(getBackups).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ search: 'failed' }), expect.any(AbortSignal)))
  await waitFor(() => expect(rowLinks()).toHaveLength(1))
})

it('filters by status and changes the server sort from a heading', async () => {
  mount()
  await screen.findByRole('table')
  await userEvent.click(screen.getByRole('button', { name: /Tarih/ }))
  await waitFor(() => expect(getBackups).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ sort: 'createdAt', dir: 'asc' }), expect.any(AbortSignal)))
  await userEvent.click(screen.getAllByRole('button', { name: /^Durum/ })[0]!)
  await userEvent.click(await screen.findByRole('button', { name: 'Başarısız' }))
  await waitFor(() => expect(getBackups).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ status: 'Failed' }), expect.any(AbortSignal)))
})

it('pages through runs with the state kept in the URL', async () => {
  vi.mocked(getBackups).mockResolvedValue({ items: [first, second], page: 2, pageSize: 25, totalCount: 30 })
  mount('/?page=2')
  await screen.findByRole('table')
  expect(getBackups).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ page: 2 }), expect.any(AbortSignal))
  await userEvent.click(screen.getByRole('button', { name: 'Önceki' }))
  await waitFor(() => expect(getBackups).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ page: 1 }), expect.any(AbortSignal)))
})

it('has no axe violations with the search field', async () => {
  mount()
  await screen.findByRole('table')
  expect(await axeViolations(document.body)).toEqual([])
})
