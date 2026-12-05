import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/platform/demo-requests/api'
import type { DemoRequest } from '@/features/platform/demo-requests/types'
import { renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { ApiError } from '@/lib/api/client'
import { PlatformDemoRequestsPage } from './platform-demo-requests-page'

vi.mock('@/features/platform/demo-requests/api')

const request = (overrides: Partial<DemoRequest> = {}): DemoRequest => ({ id: 'demo-1', name: 'Ayşe Yılmaz', company: 'Acme A.Ş.', email: 'ayse@acme.test', message: 'Yedekleme demosu istiyoruz.', createdAt: '2026-12-01T10:00:00Z', ...overrides })

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getDemoRequests).mockResolvedValue([])
  vi.mocked(api.getDemoNotificationPreference).mockResolvedValue({ enabled: false })
  vi.mocked(api.setDemoNotificationPreference).mockImplementation(async (enabled) => ({ enabled }))
})

describe('platform demo requests page', () => {
  it('lists every request with name, company, email and message, server order', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue([request({ id: 'demo-2', name: 'Mehmet Kaya', company: 'Beta Ltd', email: 'mehmet@beta.test', message: 'Fiyat bilgisi.', createdAt: '2026-12-03T10:00:00Z' }), request()])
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
  })

  it('keeps two requests with the same email and time apart', async () => {
    vi.mocked(api.getDemoRequests).mockResolvedValue([request({ id: 'a', name: 'Birinci' }), request({ id: 'b', name: 'İkinci' })])
    renderPlatform(<PlatformDemoRequestsPage />)
    expect(await screen.findByText('Birinci')).toBeVisible()
    expect(screen.getByText('İkinci')).toBeVisible()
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
})
