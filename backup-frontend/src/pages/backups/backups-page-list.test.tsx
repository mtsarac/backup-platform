import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, useNavigate } from 'react-router-dom'
import type { ReactNode } from 'react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { getAgents } from '@/features/agents/api'
import { getBackupJobs } from '@/features/backup-jobs/api'
import { getBackups } from '@/features/backups/api'
import { dateFilterInstant } from '@/features/backups/presentation'
import { makeRun } from '@/features/backups/test-data'
import type { BackupRunFilters } from '@/features/backups/types'
import { LocationProbe } from '@/features/platform/location-probe'
import { BackupsPage } from './backups-page'
import { pickDay } from '@/test/pick-day'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'

vi.mock('@/features/backups/api')
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/agents/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/restores/api', () => ({ getRestores: vi.fn(() => Promise.resolve({ items: [], totalCount: 0, page: 1, pageSize: 25 })) }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))

const runs = (count: number, offset = 0) => Array.from({ length: count }, (_, index) => makeRun({ id: `run-${offset + index}`, status: 'Succeeded', jobName: `İş ${offset + index}` }))
let total = 31
function answer(filters: BackupRunFilters) {
  const page = filters.page ?? 1
  const size = filters.pageSize ?? 25
  const first = (page - 1) * size
  return Promise.resolve({ items: first >= total ? [] : runs(Math.min(size, total - first), first), totalCount: total, page, pageSize: size })
}
const pagesAsked = () => vi.mocked(getBackups).mock.calls.map(([, filters]) => filters?.page)
const location = () => screen.getByTestId('location')

function mount(url = '/', extra?: ReactNode) {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter initialEntries={[url]}><BackupsPage /><LocationProbe />{extra}</MemoryRouter></QueryClientProvider>)
}
function NavButtons() {
  const navigate = useNavigate()
  return <><button type="button" onClick={() => navigate('/')}>ileri</button><button type="button" onClick={() => navigate(-1)}>geri</button></>
}

beforeEach(() => {
  total = 31
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getBackups).mockImplementation((_tenant, filters) => answer(filters ?? {}))
  vi.mocked(getBackupJobs).mockResolvedValue([])
  vi.mocked(getAgents).mockResolvedValue([])
})

it('keeps rapid search typing in order and does not restore a pending search after clearing', async () => {
  mount('/?search=old')
  await screen.findAllByRole('row')
  const box = screen.getByRole('searchbox', { name: 'Ara' })
  fireEvent.change(box, { target: { value: '' } })
  fireEvent.change(box, { target: { value: 'q' } })
  fireEvent.change(box, { target: { value: 'qa' } })
  expect(box).toHaveValue('qa')
  fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
  const delay = Promise.withResolvers<void>()
  setTimeout(delay.resolve, 400)
  await delay.promise
  expect(box).toHaveValue('')
  expect(location()).not.toHaveTextContent('search=')
})

describe('run history: page past the last', () => {
  it('falls back to the last page and never says there is nothing yet while there are runs', async () => {
    mount('/?page=5')
    await waitFor(() => expect(location()).toHaveTextContent('/?page=2'))
    expect(await screen.findByText('26-31 / 31 kayıt')).toBeInTheDocument()
    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(7))
    expect(pagesAsked()).toEqual([1, 1])
    expect(screen.queryByText(/Henüz yedekleme denemesi yok/)).not.toBeInTheDocument()
  })

  it('caps an absurd page before it reaches the API', async () => {
    mount('/?page=2147483648')
    await waitFor(() => expect(location()).toHaveTextContent('/?page=2'))
    expect(await screen.findByText('26-31 / 31 kayıt')).toBeInTheDocument()
    expect(pagesAsked()[0]).toBe(1)
    expect(vi.mocked(getBackups).mock.calls.every(([, filters]) => (filters?.pageSize ?? 0) <= 100)).toBe(true)
    expect(screen.queryByText(/Veriler alınamadı/)).not.toBeInTheDocument()
  })

  it('falls back to page 1 when the whole list fits on it', async () => {
    total = 10
    mount('/?page=3')
    expect(await screen.findByText('1-10 / 10 kayıt')).toBeInTheDocument()
    await waitFor(() => expect(location()).toHaveTextContent(/^\/$/))
  })
})

describe('run history: count and default order', () => {
  it('shows the record count and disabled page controls when everything fits on one page', async () => {
    total = 6
    mount()
    const paging = within(await screen.findByRole('navigation', { name: 'Yedekleme sayfaları' }))
    expect(paging.getByText('1-6 / 6 kayıt')).toBeInTheDocument()
    expect(paging.getByRole('button', { name: 'Önceki' })).toBeDisabled()
    expect(paging.getByRole('button', { name: '1. sayfa' })).toHaveAttribute('aria-current', 'page')
    expect(paging.getByRole('button', { name: 'Sonraki' })).toBeDisabled()
  })

  it('marks the Tarih column as the default order', async () => {
    mount()
    expect(await screen.findByRole('columnheader', { name: 'Tarih' })).toHaveAttribute('aria-sort', 'descending')
  })
})

describe('run history: keyboard sorting', () => {
  it('keeps focus on the header button while the sorted rows load', async () => {
    const user = userEvent.setup()
    mount()
    const button = within(await screen.findByRole('columnheader', { name: 'Başlık' })).getByRole('button')
    let release: () => void = () => undefined
    vi.mocked(getBackups).mockImplementationOnce((_tenant, filters) => new Promise(resolve => { release = () => resolve(answer(filters ?? {})) }))
    button.focus()
    await user.keyboard('{Enter}')
    await waitFor(() => expect(location()).toHaveTextContent('sort=jobName&dir=asc'))
    expect(button).toBeInTheDocument()
    expect(document.activeElement).toBe(button)
    release()
    await waitFor(() => expect(getBackups).toHaveBeenCalledTimes(2))
    expect(await screen.findAllByRole('row')).toHaveLength(26)
    expect(document.activeElement).toBe(button)
    await user.keyboard('{Enter}')
    await waitFor(() => expect(location()).toHaveTextContent('sort=jobName&dir=desc'))
  })
})

describe('run history: date filter', () => {
  it('picks a day from the Turkish calendar and writes it to the URL once', async () => {
    mount()
    await screen.findAllByRole('row')
    await pickDay('Oluşturulma başlangıcı', '2026-11-19', /^19 Kasım 2026/)
    expect(location()).toHaveTextContent('/?from=2026-11-19')
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('19 Kas 2026')
    await waitFor(() => expect(vi.mocked(getBackups).mock.lastCall?.[1]).toMatchObject({ from: dateFilterInstant('2026-11-19') }))
  })

  it('shows the selected day in the calendar and clears it from the picker', async () => {
    mount('/?from=2026-11-19')
    await screen.findAllByRole('row')
    await userEvent.click(screen.getByRole('button', { name: /^Tarih aralığı/ }))
    expect(await screen.findByRole('button', { name: /19 Kasım 2026/ })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Tarihi temizle' }))
    expect(location()).toHaveTextContent(/^\/$/)
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('Tarih aralığı')
  })

  it('keeps a to-only range valid and asks for the inclusive end of that day', async () => {
    mount('/?to=2026-11-20')
    await screen.findAllByRole('row')
    await waitFor(() => expect(vi.mocked(getBackups).mock.lastCall?.[1]).toMatchObject({ to: dateFilterInstant('2026-11-20', true) }))
    expect(vi.mocked(getBackups).mock.lastCall?.[1]?.from).toBeUndefined()
  })

  it('clears both endpoints together and restores every row', async () => {
    mount('/?from=2026-11-19&to=2026-11-20')
    await screen.findAllByRole('row')
    await userEvent.click(screen.getByRole('button', { name: /^Tarih aralığı/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Tarihi temizle' }))
    expect(location()).toHaveTextContent(/^\/$/)
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('Tarih aralığı')
    await waitFor(() => expect(vi.mocked(getBackups).mock.lastCall?.[1]?.from).toBeUndefined())
    expect(vi.mocked(getBackups).mock.lastCall?.[1]?.to).toBeUndefined()
  })

  it('keeps the URL range and the rows after browser Back', async () => {
    mount('/?from=2026-11-19&to=2026-11-20', <NavButtons />)
    await screen.findAllByRole('row')
    await userEvent.click(screen.getByRole('button', { name: 'ileri' }))
    expect(location()).toHaveTextContent(/^\/$/)
    await userEvent.click(screen.getByRole('button', { name: 'geri' }))
    expect(location()).toHaveTextContent('from=2026-11-19')
    expect(location()).toHaveTextContent('to=2026-11-20')
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('19 Kas 2026 - 20 Kas 2026')
    await waitFor(() => expect(vi.mocked(getBackups).mock.lastCall?.[1]).toMatchObject({ from: dateFilterInstant('2026-11-19'), to: dateFilterInstant('2026-11-20', true) }))
  })

  it('says a start after the end next to the date fields and sends nothing for it', async () => {
    mount('/?from=2026-12-01&to=2026-01-01')
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Başlangıç tarihi bitiş tarihinden sonra olamaz.')
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toBeInTheDocument()
    expect(getBackups).not.toHaveBeenCalled()
    expect(screen.queryByText(/Veriler alınamadı/)).not.toBeInTheDocument()
    await pickDay('Oluşturulma başlangıcı', '2026-01-01', /^1 Ocak 2026/)
    expect(await screen.findAllByRole('row')).not.toHaveLength(0)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })
})
