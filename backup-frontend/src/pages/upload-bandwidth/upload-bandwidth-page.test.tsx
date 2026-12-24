import { fireEvent, screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { deleteBandwidthProfile, getBandwidthProfiles, getUploadBandwidth, saveBandwidthProfile, setUploadBandwidth } from '@/features/upload-bandwidth/api'
import { ApiError } from '@/lib/api/client'
import { SettingsLayout } from '@/pages/settings/settings-layout'
import { UploadBandwidthPage } from './upload-bandwidth-page'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { name: 'Acme A.Ş.' } }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: 'UserAdmin' } }) }))
vi.mock('@/features/upload-bandwidth/api')

const limits = {
  minimumBytesPerSecond: 16_000, maximumBytesPerSecond: 100_000_000_000,
  tenant: { bytesPerSecond: 12_500_000 as number | null, profileId: null }, agents: [], jobs: [],
}
const rawRate = /\d B\/sn/

function mount() {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><MemoryRouter initialEntries={['/']}><UploadBandwidthPage /></MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getUploadBandwidth).mockResolvedValue(limits)
  vi.mocked(getBandwidthProfiles).mockResolvedValue([])
  vi.mocked(setUploadBandwidth).mockResolvedValue({ scope: 'tenant', scopeId: 'tenant-a', bytesPerSecond: null })
})

describe('upload bandwidth page', () => {
  it('shows the workspace limit in a friendly unit as one of the settings sections, with no agent or job tabs', async () => {
    mount()
    expect(await screen.findByText('100 Mbit/sn')).toBeInTheDocument()
    expect(screen.queryByText(rawRate)).not.toBeInTheDocument()
    expect(screen.queryByRole('tab', { name: 'Yedekleme bilgisayarları' })).not.toBeInTheDocument()
    expect(screen.queryByRole('tab', { name: 'Yedekleme işleri' })).not.toBeInTheDocument()
    expect(screen.getByText('Tüm sabit sınırlar geçerlidir; profil bunları yalnızca düşürebilir.')).toBeVisible()
  })

  it('keeps the exact bytes per second under collapsed technical details', async () => {
    mount()
    await screen.findByText('100 Mbit/sn')
    expect(screen.queryByText('12.500.000 B/sn')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(await screen.findByText('12.500.000 B/sn')).toBeInTheDocument()
  })

  it('edits the workspace limit in Mbit/s and saves bytes per second', async () => {
    mount()
    await userEvent.click(await screen.findByRole('button', { name: /Düzenle/ }))
    await screen.findByRole('dialog')
    fireEvent.change(screen.getByLabelText('Hız sınırı'), { target: { value: '20' } })
    await userEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(setUploadBandwidth).toHaveBeenCalledWith('tenant-a', { scope: 'tenant' }, 2_500_000, undefined))
  })

  it('guides to creating a profile when none exists', async () => {
    mount()
    expect(await screen.findByText(/Henüz profil yok/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Yeni profil' })).toBeInTheDocument()
  })

  it('lists profiles and deletes one only after confirmation', async () => {
    vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p1', name: 'Gece', timeZoneId: 'Europe/Istanbul', windows: [] }])
    mount()
    const row = await screen.findByRole('row', { name: /Gece/ })
    expect(row).toHaveTextContent('Zaman penceresi tanımlı değil.')
    await userEvent.click(await screen.findByRole('button', { name: /^İşlemler/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Sil' }))
    expect(deleteBandwidthProfile).not.toHaveBeenCalled()
    await userEvent.click(await screen.findByRole('button', { name: 'Profili sil' }))
    await waitFor(() => expect(deleteBandwidthProfile).toHaveBeenCalledWith('tenant-a', 'p1'))
  })

  it('keeps the time zone of a profile edited from another time zone', async () => {
    setViewport(true)
    const timeZoneId = 'Pacific/Chatham'
    vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p1', name: 'Gece', timeZoneId, windows: [] }])
    mount()
    await userEvent.click(await screen.findByRole('button', { name: /^İşlemler/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBandwidthProfile).toHaveBeenCalledWith('tenant-a', expect.objectContaining({ id: 'p1', timeZoneId })))
  })

  it('keeps a profile with no time window last when sorting by window either way', async () => {
    setViewport(true)
    vi.mocked(getBandwidthProfiles).mockResolvedValue([
      { id: 'p1', name: 'Aaa', timeZoneId: 'Europe/Istanbul', windows: [] },
      { id: 'p2', name: 'Bbb', timeZoneId: 'Europe/Istanbul', windows: [{ dayOfWeek: 1, startTime: '01:00:00', endTime: '02:00:00', bytesPerSecond: 16_000 }] },
    ])
    mount()
    await screen.findByRole('row', { name: /Aaa/ })
    const header = () => screen.getByRole('button', { name: 'Zaman penceresi' })
    for (let click = 0; click < 2; click++) {
      await userEvent.click(header())
      expect(header().closest('table')!.querySelectorAll('tbody tr')[1]).toHaveTextContent('Aaa')
    }
  })

  it('shows an error with a retry when profiles cannot be loaded', async () => {
    vi.mocked(getBandwidthProfiles).mockRejectedValue(new ApiError(500, { code: 'x' }))
    mount()
    expect(await screen.findByRole('alert')).toHaveTextContent('Veriler alınamadı')
  })

  it('shows only the limit on small screens, with no edit or profile creation', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByText('100 Mbit/sn')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Düzenle/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Yeni profil' })).not.toBeInTheDocument()
  })

  it('has no axe violations in the settings layout', async () => {
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><MemoryRouter initialEntries={['/tenants/tenant-a/settings/bandwidth']}><Routes><Route path="/tenants/:tenantId/settings" element={<SettingsLayout />}><Route path="bandwidth" element={<UploadBandwidthPage />} /></Route></Routes></MemoryRouter></QueryClientProvider>)
    await screen.findByText('100 Mbit/sn')
    expect(await axeViolations(document.body)).toEqual([])
  })
})
