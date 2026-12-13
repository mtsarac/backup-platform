import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/platform/demo-requests/api'
import type { DemoRequest } from '@/features/platform/demo-requests/types'
import { renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { PlatformDemoRequestsPage } from './platform-demo-requests-page'
import { axeViolations } from '@/test/axe'

vi.mock('@/features/platform/demo-requests/api')

const request = (overrides: Partial<DemoRequest> = {}): DemoRequest => ({ id: 'demo-1', name: 'Ayşe Yılmaz', company: 'Acme A.Ş.', email: 'ayse@acme.test', message: 'Yedekleme demosu istiyoruz.', createdAt: '2026-12-01T10:00:00Z', ...overrides })

const page = (items: DemoRequest[], totalCount = items.length) => ({ items, totalCount, page: 1, pageSize: 25 })

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getDemoRequests).mockResolvedValue(page([]))
  vi.mocked(api.getDemoNotificationPreference).mockResolvedValue({ enabled: false })
  vi.mocked(api.setDemoNotificationPreference).mockImplementation(async (enabled) => ({ enabled }))
})

describe('platform demo requests page', () => {
  it('lists the requested page with name, company, email and message in the order the server returned', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue(page([request({ id: 'demo-2', name: 'Mehmet Kaya', company: 'Beta Ltd', email: 'mehmet@beta.test', message: 'Fiyat bilgisi.', createdAt: '2026-12-03T10:00:00Z' }), request()]))
    renderPlatform(<PlatformDemoRequestsPage />)
    expect(screen.getByRole('heading', { level: 1, name: 'Demo talepleri' })).toBeVisible()
    await screen.findByText('Mehmet Kaya')
    const rows = within(screen.getByRole('table', { name: 'Demo talepleri' })).getAllByRole('row').slice(1)
    expect(rows).toHaveLength(2)
    expect(rows[0]).toHaveTextContent('Mehmet Kaya')
    expect(rows[0]).toHaveTextContent('Beta Ltd')
    expect(rows[0]).toHaveTextContent('mehmet@beta.test')
    expect(rows[0]).toHaveTextContent('Fiyat bilgisi.')
    expect(rows[1]).toHaveTextContent('Ayşe Yılmaz')
    expect(api.getDemoRequests).toHaveBeenCalledWith({ page: 1, pageSize: 25 }, expect.anything())
  })

  it('keeps two requests with the same email and time apart', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue(page([request({ id: 'a', name: 'Birinci' }), request({ id: 'b', name: 'İkinci' })]))
    renderPlatform(<PlatformDemoRequestsPage />)
    expect(await screen.findByText('Birinci')).toBeVisible()
    expect(screen.getByText('İkinci')).toBeVisible()
  })

  it('asks the server to sort by a column header and to flip the direction on a second click', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue(page([request({ id: 'a', name: 'Zeynep' })]))
    renderPlatform(<PlatformDemoRequestsPage />)
    await screen.findByText('Zeynep')
    await userEvent.click(screen.getByRole('button', { name: 'Şirket' }))
    await waitFor(() => expect(api.getDemoRequests).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'company', dir: 'asc' }, expect.anything()))
    await userEvent.click(screen.getByRole('button', { name: 'Şirket' }))
    await waitFor(() => expect(api.getDemoRequests).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, sort: 'company', dir: 'desc' }, expect.anything()))
  })

  it('sends the search text to the server, shows the no match message and can clear the filter', async () => {
    vi.mocked(api.getDemoRequests).mockImplementation(async (params) => params.search ? page([]) : page([request({ id: 'a', name: 'Zeynep' })]))
    renderPlatform(<PlatformDemoRequestsPage />)
    await screen.findByText('Zeynep')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Ara' }), 'bulunmaz')
    await waitFor(() => expect(api.getDemoRequests).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, search: 'bulunmaz' }, expect.anything()))
    expect(await screen.findByText('Filtrelere uygun demo talebi bulunamadı.')).toBeVisible()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByText('Zeynep')).toBeVisible()
  })

  it('requests the next page from the server instead of slicing a full list', async () => {
    vi.mocked(api.getDemoRequests).mockImplementation(async (params) => params.page === 2
      ? { items: [request({ id: 'id-25', name: 'Kişi 25' })], totalCount: 26, page: 2, pageSize: 25 }
      : { items: Array.from({ length: 25 }, (_, index) => request({ id: `id-${index}`, name: `Kişi ${String(index).padStart(2, '0')}` })), totalCount: 26, page: 1, pageSize: 25 })
    renderPlatform(<PlatformDemoRequestsPage />)
    await screen.findByText('Kişi 00')
    expect(screen.queryByText('Kişi 25')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(await screen.findByText('Kişi 25')).toBeVisible()
    expect(api.getDemoRequests).toHaveBeenLastCalledWith({ page: 2, pageSize: 25 }, expect.anything())
    expect(screen.queryByText('Kişi 00')).not.toBeInTheDocument()
  })

  it('shows a loading state while the list loads', async () => {
    vi.mocked(api.getDemoRequests).mockReturnValue(new Promise(() => {}))
    renderPlatform(<PlatformDemoRequestsPage />)
    expect(await screen.findByRole('status', { name: 'Demo talepleri' })).toBeVisible()
  })

  it('shows an error with a retry that reloads the list', async () => {
    vi.mocked(api.getDemoRequests).mockRejectedValueOnce(new ApiError(500)).mockResolvedValue(page([request()]))
    renderPlatform(<PlatformDemoRequestsPage />)
    await userEvent.click(await screen.findByRole('button', { name: /tekrar|dene|yenile/i }))
    expect(await screen.findByText('Ayşe Yılmaz')).toBeVisible()
  })

  it('says when no one has asked for a demo yet', async () => {
    renderPlatform(<PlatformDemoRequestsPage />)
    expect(await screen.findByText('Henüz demo talebi yok.')).toBeVisible()
  })

  it('shows the notification preference off by default and saves an opt in', async () => {
    renderPlatform(<PlatformDemoRequestsPage />)
    const box = await screen.findByRole('checkbox', { name: 'Yeni demo taleplerinde bana bildirim gönder' })
    expect(box).not.toBeChecked()
    await userEvent.click(box)
    await waitFor(() => expect(api.setDemoNotificationPreference).toHaveBeenCalledWith(true))
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Yeni demo taleplerinde bana bildirim gönder' })).toBeChecked())
  })

  it('reflects a saved opt in and can opt out again', async () => {
    vi.mocked(api.getDemoNotificationPreference).mockResolvedValue({ enabled: true })
    renderPlatform(<PlatformDemoRequestsPage />)
    const box = await screen.findByRole('checkbox', { name: 'Yeni demo taleplerinde bana bildirim gönder' })
    await waitFor(() => expect(box).toBeChecked())
    await userEvent.click(box)
    await waitFor(() => expect(api.setDemoNotificationPreference).toHaveBeenCalledWith(false))
  })

  it('tells a signed in non PlatformAdmin that the page is for platform operators', async () => {
    vi.mocked(api.getDemoRequests).mockRejectedValue(new ApiError(403))
    renderPlatform(<PlatformDemoRequestsPage />, { user: tenantOwner })
    expect(await screen.findByRole('alert')).toBeVisible()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('changes page size from the shared footer and keeps it in the URL', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue(page([request()], 60))
    renderPlatform(<PlatformDemoRequestsPage />)
    await screen.findByText('Ayşe Yılmaz')
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('pageSize=50'))
    await waitFor(() => expect(api.getDemoRequests).toHaveBeenLastCalledWith({ page: 1, pageSize: 50 }, expect.anything()))
  })

  it('has no accessibility violations', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue(page([request()]))
    const { container } = renderPlatform(<PlatformDemoRequestsPage />)
    await screen.findByText('Ayşe Yılmaz')
    expect(await axeViolations(container)).toEqual([])
  })
})
