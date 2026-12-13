import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { deleteBandwidthProfile, getBandwidthProfiles, getUploadBandwidth, saveBandwidthProfile, setUploadBandwidth } from '@/features/upload-bandwidth/api'
import { ApiError } from '@/lib/api/client'
import { SettingsLayout } from '@/pages/settings/settings-layout'
import { UploadBandwidthPage } from './upload-bandwidth-page'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { name: 'Acme A.Ş.' } }))
const jobs = vi.hoisted(() => vi.fn())
const agents = vi.hoisted(() => vi.fn())
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/upload-bandwidth/api')
vi.mock('@/features/agents/api', () => ({ getAgents: agents }))
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJobs: jobs }))

const limits = {
  minimumBytesPerSecond: 16_000, maximumBytesPerSecond: 100_000_000_000,
  tenant: { bytesPerSecond: 12_500_000 as number | null, profileId: null }, agents: [{ agentId: 'agent-a', bytesPerSecond: 1_250_000, profileId: null }], jobs: [{ jobId: 'job-a', bytesPerSecond: 16_000, profileId: null }],
}
function Location() {
  const { search } = useLocation()
  return <output data-testid="location">{search}</output>
}
function mount(initialEntry = '/') {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><MemoryRouter initialEntries={[initialEntry]}><UploadBandwidthPage /><Location /></MemoryRouter></QueryClientProvider>)
}
const openTab = async (name: RegExp) => fireEvent.click(await screen.findByRole('tab', { name }))
const row = (name: string) => screen.getByRole('row', { name: new RegExp(`^${name}`) })
const technicalDetails = async () => {
  await userEvent.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
  return within(screen.getByRole('region', { name: 'Teknik ayrıntılar' }))
}
const rawRate = /\d B\/sn/
const rowAction = async (name: string, item: string) => {
  fireEvent.click(await screen.findByRole('button', { name: new RegExp(`^İşlemler\\W+${name}$`) }))
  fireEvent.click(await screen.findByRole('menuitem', { name: item }))
}

beforeEach(() => {
  vi.clearAllMocks()
  agents.mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL-01' }, { agentId: 'agent-b', hostName: 'SQL-02' }])
  jobs.mockResolvedValue([{ id: 'job-a', name: 'Günlük ERP', agentName: 'SQL-01' }])
  vi.mocked(getUploadBandwidth).mockResolvedValue(limits)
  vi.mocked(getBandwidthProfiles).mockResolvedValue([])
  vi.mocked(setUploadBandwidth).mockResolvedValue({ scope: 'agent', scopeId: 'agent-b', bytesPerSecond: null })
})

const browserZone = Intl.DateTimeFormat().resolvedOptions().timeZone

describe('upload bandwidth page', () => {
  it('shows tenant, agent and job limits in a friendly unit, Unlimited for missing ones, and never a raw bytes-per-second value', async () => {
    mount()
    expect(screen.getByText('Acme A.Ş. · Yedeklerin ne kadar hızlı yükleneceğini sınırlayın.')).toBeInTheDocument()
    expect(await screen.findByTestId('tenant-limit')).toHaveTextContent('100 Mbit/sn')
    expect(screen.getByTestId('tenant-limit')).not.toHaveTextContent(rawRate)
    await openTab(/^Yedekleme bilgisayarları$/)
    expect(await screen.findByRole('row', { name: /^SQL-01/ })).toBeInTheDocument()
    expect(row('SQL-01')).toHaveTextContent('10 Mbit/sn')
    expect(row('SQL-01')).not.toHaveTextContent(rawRate)
    expect(row('SQL-02')).toHaveTextContent('Sınırsız')
    await openTab(/^Yedekleme işleri$/)
    expect(await screen.findByRole('row', { name: /^Günlük ERP/ })).toHaveTextContent('0,128 Mbit/sn')
    expect(row('Günlük ERP')).not.toHaveTextContent(rawRate)
  })

  it('keeps the exact bytes per second under collapsed technical details on every tab', async () => {
    mount()
    await screen.findByTestId('tenant-limit')
    expect(screen.queryByText('12.500.000 B/sn')).not.toBeInTheDocument()
    expect((await technicalDetails()).getByText('12.500.000 B/sn')).toBeInTheDocument()
    await openTab(/^Yedekleme bilgisayarları$/)
    await screen.findByRole('row', { name: /^SQL-01/ })
    expect((await technicalDetails()).getByText('1.250.000 B/sn')).toBeInTheDocument()
    await openTab(/^Yedekleme işleri$/)
    await screen.findByRole('row', { name: /^Günlük ERP/ })
    expect((await technicalDetails()).getByText('16.000 B/sn')).toBeInTheDocument()
  })

  it('summarizes limits and manual resume, with precedence and exceptions available on demand', async () => {
    mount()
    expect(await screen.findByText('Tüm sabit sınırlar geçerlidir; profil bunları yalnızca düşürebilir.')).toBeVisible()
    expect(screen.getByText(/kendiliğinden devam etmez/)).toBeVisible()
    const summary = screen.getByText('Hangi sınır geçerli?', { selector: 'summary' })
    expect(summary.parentElement).not.toHaveAttribute('open')
    await userEvent.click(summary)
    const help = summary.parentElement!
    expect(help).toHaveTextContent('Çalışma alanı sınırı, eşzamanlı yüklemelerin toplamını sınırlar.')
    expect(help).toHaveTextContent('Önce yedekleme işinin, sonra yedekleme bilgisayarının, en son çalışma alanının profili kullanılır.')
    expect(help).toHaveTextContent('Profil saatleri dışında yalnızca sabit sınırlar geçerlidir.')
    expect(help).toHaveTextContent(/geri yükleme/i)
    expect(help).not.toHaveTextContent(rawRate)
  })

  it('shows what will be saved in the limit dialog only as an exact value under technical details', async () => {
    mount()
    await openTab(/^Yedekleme bilgisayarları$/)
    await rowAction('SQL-01', 'Düzenle')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).queryByText('1.250.000 B/sn')).not.toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Teknik ayrıntılar' }))
    const details = within(dialog).getByRole('region', { name: 'Teknik ayrıntılar' })
    expect(within(details).getByText('1.250.000 B/sn')).toBeInTheDocument()
    fireEvent.change(within(dialog).getByLabelText('Hız sınırı'), { target: { value: '20' } })
    expect(within(details).getByText('2.500.000 B/sn')).toBeInTheDocument()
    expect(within(dialog).queryByText(rawRate, { ignore: '[role=region] *' })).not.toBeInTheDocument()
  })

  it('saves an agent limit in bytes per second after unit conversion', async () => {
    mount()
    await openTab(/^Yedekleme bilgisayarları$/)
    await rowAction('SQL-02', 'Düzenle')
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByLabelText("Sınırsız (sınır yok)"))
    fireEvent.change(within(dialog).getByLabelText('Hız sınırı'), { target: { value: '20' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(setUploadBandwidth).toHaveBeenCalledWith('tenant-a', { scope: 'agent', id: 'agent-b' }, 2_500_000))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })

  it('opens an existing limit in its clean unit and removes it with Unlimited (null)', async () => {
    mount()
    await openTab(/^Yedekleme bilgisayarları$/)
    await rowAction('SQL-01', 'Düzenle')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByLabelText('Hız sınırı')).toHaveValue('10')
    expect(within(dialog).queryByLabelText('Birim')).not.toBeInTheDocument()
    fireEvent.click(within(dialog).getByLabelText("Sınırsız (sınır yok)"))
    expect(within(dialog).getByLabelText('Hız sınırı')).toBeDisabled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(setUploadBandwidth).toHaveBeenCalledWith('tenant-a', { scope: 'agent', id: 'agent-a' }, null))
  })

  it('blocks out-of-range values client-side', async () => {
    mount()
    await openTab(/^Yedekleme işleri$/)
    await rowAction('Günlük ERP', 'Düzenle')
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('Hız sınırı'), { target: { value: '0,1' } })
    expect(within(dialog).getByText(/arasında olmalıdır/)).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Kaydet' })).toBeDisabled()
    expect(setUploadBandwidth).not.toHaveBeenCalled()
  })

  it('keeps the dialog open and shows the server error', async () => {
    vi.mocked(setUploadBandwidth).mockRejectedValue(new ApiError(400, { error: 'invalid_request', field: 'bytesPerSecond', code: 'out_of_range' }))
    mount()
    fireEvent.click(await screen.findByRole('button', { name: /^Düzenle\W+Acme/ }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('izin verilen aralığın dışında')
    expect(screen.getByRole('dialog')).toBeInTheDocument()
  })
  it('keeps each tab and its search in the URL independently', async () => {
    mount('?tab=agents&agents-search=SQL')
    expect(await screen.findByRole('searchbox', { name: 'Yedekleme bilgisayarı ara' })).toHaveValue('SQL')
    await openTab(/^Yedekleme işleri$/)
    const search = await screen.findByRole('searchbox', { name: 'Yedekleme işi ara' })
    expect(search).toHaveValue('')
    fireEvent.change(search, { target: { value: 'ERP' } })
    fireEvent.blur(search)
    expect(screen.getByTestId('location')).toHaveTextContent('jobs-search=ERP')
    expect(screen.getByTestId('location')).toHaveTextContent('agents-search=SQL')
    await openTab(/^Yedekleme bilgisayarları$/)
    expect(screen.getByRole('searchbox', { name: 'Yedekleme bilgisayarı ara' })).toHaveValue('SQL')
    expect(screen.getByTestId('location')).toHaveTextContent('tab=agents')
  })

  it('searches Backup Jobs and pages locally in groups of 25', async () => {
    jobs.mockResolvedValue(Array.from({ length: 26 }, (_, index) => ({ id: `job-${index + 1}`, name: `Backup ${String(index + 1).padStart(2, '0')}`, agentName: 'SQL-01' })))
    mount()
    await openTab(/^Yedekleme işleri$/)
    await screen.findByRole('row', { name: /^Backup 01/ })
    expect(screen.getAllByRole('row')).toHaveLength(26)
    expect(screen.queryByRole('row', { name: /^Backup 26/ })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(screen.getByRole('row', { name: /^Backup 26/ })).toBeInTheDocument()
    expect(screen.queryByRole('row', { name: /^Backup 01/ })).not.toBeInTheDocument()
    fireEvent.change(screen.getByRole('searchbox', { name: 'Yedekleme işi ara' }), { target: { value: 'Backup 01' } })
    fireEvent.blur(screen.getByRole('searchbox', { name: 'Yedekleme işi ara' }))
    expect(screen.getByRole('row', { name: /^Backup 01/ })).toBeInTheDocument()
    expect(screen.queryByRole('row', { name: /^Backup 26/ })).not.toBeInTheDocument()
    expect(screen.getAllByRole('row')).toHaveLength(2)
  })

  it('restores agent search and sort from the URL and sorts by enrollment by default', async () => {
    agents.mockResolvedValue([
      { agentId: 'a', hostName: 'Alpha', enrolledAt: '2024-01-01T00:00:00Z' },
      { agentId: 'b', hostName: 'Beta', enrolledAt: '2025-01-01T00:00:00Z' },
    ])
    mount()
    await openTab(/^Yedekleme bilgisayarları$/)
    await screen.findByRole('row', { name: /^Beta/ })
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Beta')
    fireEvent.click(screen.getByRole('button', { name: /Yedekleme bilgisayarı/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Alpha')
    expect(screen.getByTestId('location')).toHaveTextContent('agents-sort=name')
    fireEvent.change(screen.getByRole('searchbox', { name: 'Yedekleme bilgisayarı ara' }), { target: { value: 'Beta' } })
    fireEvent.blur(screen.getByRole('searchbox', { name: 'Yedekleme bilgisayarı ara' }))
    expect(screen.getByTestId('location')).toHaveTextContent('agents-search=Beta')
    expect(screen.queryByRole('row', { name: /^Alpha/ })).not.toBeInTheDocument()
  })

  it('restores job search and sort from the URL and defaults to newest', async () => {
    jobs.mockResolvedValue([
      { id: 'a', name: 'Alpha', agentName: 'SQL-01', createdAt: '2024-01-01T00:00:00Z' },
      { id: 'b', name: 'Beta', agentName: 'SQL-02', createdAt: '2025-01-01T00:00:00Z' },
    ])
    mount('?tab=jobs&jobs-sort=name&jobs-dir=asc&jobs-search=SQL')
    await openTab(/^Yedekleme işleri$/)
    await screen.findByRole('row', { name: /^Alpha/ })
    expect(screen.getByRole('searchbox', { name: 'Yedekleme işi ara' })).toHaveValue('SQL')
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Alpha')
    fireEvent.click(screen.getByRole('button', { name: /Oluşturulma/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Beta')
    fireEvent.click(screen.getByRole('button', { name: /Yedekleme bilgisayarı/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Alpha')
    expect(screen.getByTestId('location')).toHaveTextContent('jobs-sort=agent')
  })

  it('sorts numeric limits and assigned profile names for both tables', async () => {
    vi.mocked(getUploadBandwidth).mockResolvedValue({
      ...limits,
      agents: [{ agentId: 'agent-a', bytesPerSecond: 100, profileId: 'z' }, { agentId: 'agent-b', bytesPerSecond: 20, profileId: 'a' }],
      jobs: [{ jobId: 'a', bytesPerSecond: 100, profileId: 'z' }, { jobId: 'b', bytesPerSecond: 20, profileId: 'a' }],
    })
    vi.mocked(getBandwidthProfiles).mockResolvedValue([
      { id: 'z', name: 'Zulu', timeZoneId: 'UTC', windows: [] },
      { id: 'a', name: 'Alpha', timeZoneId: 'UTC', windows: [] },
    ])
    jobs.mockResolvedValue([{ id: 'a', name: 'Job A' }, { id: 'b', name: 'Job B' }])
    mount()
    await openTab(/^Yedekleme bilgisayarları$/)
    await screen.findByRole('row', { name: /^SQL-01/ })
    fireEvent.click(screen.getByRole('button', { name: /Hız sınırı/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('SQL-02')
    fireEvent.click(screen.getByRole('button', { name: /Bant genişliği profili/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('SQL-02')
    await openTab(/^Yedekleme işleri$/)
    await screen.findByRole('row', { name: /^Job A/ })
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Job A')
    fireEvent.click(screen.getByRole('button', { name: /Hız sınırı/ }))
    expect(screen.getAllByRole('row')[1]).toHaveTextContent('Job B')
  })

  it('creates an explicit pause window as zero and round-trips it without showing an unlimited or zero-rate label', async () => {
    const profile = { id: 'pause-profile', name: 'Mesai molası', timeZoneId: browserZone, windows: [{ dayOfWeek: 1, startTime: '09:00:00', endTime: '18:00:00', bytesPerSecond: 0 }] }
    vi.mocked(saveBandwidthProfile).mockResolvedValue(profile)
    mount()
    await openTab(/^Profiller$/)
    fireEvent.click(await screen.findByRole('button', { name: 'Yeni profil' }))
    let dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('Profil adı'), { target: { value: profile.name } })
    expect(within(dialog).queryByLabelText(/Zaman Dilimi/)).not.toBeInTheDocument()
    fireEvent.change(within(dialog).getByLabelText('Pencere davranışı'), { target: { value: 'pause' } })
    expect(within(dialog).getByLabelText('Hız limiti')).toBeDisabled()
    expect(within(dialog).queryByLabelText('Hız birimi')).not.toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: /Pencereyi listeye ekle/ }))
    expect(within(dialog).getByText(/09:00 - 18:00 → Aktarımı duraklat/)).toBeInTheDocument()
    vi.mocked(getBandwidthProfiles).mockResolvedValue([profile])
    fireEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBandwidthProfile).toHaveBeenCalledWith('tenant-a', { id: undefined, name: profile.name, timeZoneId: browserZone, windows: profile.windows }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(await screen.findByText('Pazartesi 09:00–18:00: Aktarımı duraklat')).toBeInTheDocument()
    await rowAction('Mesai molası', 'Düzenle')
    dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/09:00 - 18:00 → Aktarımı duraklat/)).toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBandwidthProfile).toHaveBeenLastCalledWith('tenant-a', profile))
  })

  it('requires explicit pause selection instead of accepting a zero rate as a static-style limit', async () => {
    mount()
    await openTab(/^Profiller$/)
    fireEvent.click(await screen.findByRole('button', { name: 'Yeni profil' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('Hız limiti'), { target: { value: '0' } })
    expect(within(dialog).getByRole('button', { name: /Pencereyi listeye ekle/ })).toBeDisabled()
    fireEvent.change(within(dialog).getByLabelText('Pencere davranışı'), { target: { value: 'pause' } })
    expect(within(dialog).getByRole('button', { name: /Pencereyi listeye ekle/ })).toBeEnabled()
  })

  it('reads each profile as a plain schedule, with the exact rates, time zone and ID under technical details', async () => {
    const profile = {
      id: 'profile-1', name: 'Mesai', timeZoneId: 'Europe/Istanbul',
      windows: [1, 2, 3, 4, 5].map(dayOfWeek => ({ dayOfWeek, startTime: '09:00:00', endTime: '18:00:00', bytesPerSecond: 1_250_000 }))
        .concat([6, 0].map(dayOfWeek => ({ dayOfWeek, startTime: '09:00:00', endTime: '18:00:00', bytesPerSecond: 0 }))),
    }
    vi.mocked(getBandwidthProfiles).mockResolvedValue([profile])
    mount()
    await openTab(/^Profiller$/)
    expect(await screen.findByText('Hafta içi 09:00–18:00: 10 Mbit/sn')).toBeInTheDocument()
    expect(screen.getByText('Hafta sonu 09:00–18:00: Aktarımı duraklat')).toBeInTheDocument()
    expect(screen.getByText('Diğer saatlerde sınırsız.')).toBeInTheDocument()
    expect(screen.queryByText(rawRate)).not.toBeInTheDocument()
    expect(screen.queryByText('Europe/Istanbul')).not.toBeInTheDocument()
    const technical = await technicalDetails()
    expect(technical.getByText('profile-1')).toBeInTheDocument()
    expect(technical.getByText('Europe/Istanbul')).toBeInTheDocument()
    expect(technical.getAllByText('1.250.000 B/sn')).toHaveLength(5)
  })

  it('guides to the one primary action when no profile exists', async () => {
    mount()
    await openTab(/^Profiller$/)
    expect(await screen.findByText(/Henüz profil yok/)).toBeInTheDocument()
    expect(await screen.findByRole('button', { name: 'Yeni profil' })).toBeInTheDocument()
  })

  it('lists profiles in a table and deletes one only after confirmation', async () => {
    const profile = { id: 'profile-1', name: 'Mesai', timeZoneId: 'Europe/Istanbul', windows: [{ dayOfWeek: 1, startTime: '09:00:00', endTime: '18:00:00', bytesPerSecond: 1_250_000 }] }
    vi.mocked(getBandwidthProfiles).mockResolvedValue([profile])
    vi.mocked(deleteBandwidthProfile).mockResolvedValue(undefined)
    mount()
    await openTab(/^Profiller$/)
    expect(await screen.findByRole('table', { name: 'Bant genişliği profilleri' })).toBeInTheDocument()
    expect(row('Mesai')).toHaveTextContent('Pazartesi 09:00–18:00: 10 Mbit/sn')
    await rowAction('Mesai', 'Sil')
    const dialog = await screen.findByRole('alertdialog', { name: /Mesai/ })
    expect(deleteBandwidthProfile).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Profili sil' }))
    await waitFor(() => expect(deleteBandwidthProfile).toHaveBeenCalledWith('tenant-a', 'profile-1'))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
  })

  it('shows an error with a retry when the profiles cannot be loaded', async () => {
    vi.mocked(getBandwidthProfiles).mockRejectedValueOnce(new ApiError(503, { error: 'service_unavailable' })).mockResolvedValue([])
    mount()
    await openTab(/^Profiller$/)
    fireEvent.click(await screen.findByRole('button', { name: /tekrar|dene|yenile/i }))
    expect(await screen.findByText(/Henüz profil yok/)).toBeInTheDocument()
  })

  it('shows only the limits on small screens, with no way to edit, assign, create or delete', async () => {
    setViewport(false)
    vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p', name: 'Mesai', timeZoneId: 'UTC', windows: [] }])
    mount()
    await screen.findByTestId('tenant-limit')
    expect(screen.queryByRole('button', { name: /Düzenle|Profil ata/ })).not.toBeInTheDocument()
    await openTab(/^Yedekleme bilgisayarları$/)
    expect(await screen.findByRole('list', { name: 'Yedekleme bilgisayarı sınırları' })).toHaveTextContent('SQL-01')
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    await openTab(/^Yedekleme işleri$/)
    expect(await screen.findByRole('list', { name: 'Yedekleme işi sınırları' })).toHaveTextContent('Günlük ERP')
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    await openTab(/^Profiller$/)
    expect(await screen.findByRole('list', { name: 'Bant genişliği profilleri' })).toHaveTextContent('Mesai')
    expect(screen.queryByRole('button', { name: /İşlemler|Yeni profil/ })).not.toBeInTheDocument()
  })

  it('has no axe violations in the settings layout on every bandwidth tab', async () => {
    vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p', name: 'Mesai', timeZoneId: 'UTC', windows: [{ dayOfWeek: 1, startTime: '09:00:00', endTime: '18:00:00', bytesPerSecond: 0 }] }])
    const { container } = render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter initialEntries={['/tenants/tenant-a/settings/bandwidth']}><Routes>
      <Route path="/tenants/:tenantId/settings" element={<SettingsLayout />}><Route path="bandwidth" element={<UploadBandwidthPage />} /></Route>
    </Routes></MemoryRouter></QueryClientProvider>)
    await screen.findByTestId('tenant-limit')
    expect(await axeViolations(container)).toEqual([])
    for (const [tab, ready] of [[/^Yedekleme bilgisayarları$/, 'SQL-01'], [/^Yedekleme işleri$/, 'Günlük ERP'], [/^Profiller$/, 'Mesai']] as const) {
      await openTab(tab)
      await screen.findByRole('row', { name: new RegExp(`^${ready}`) })
      expect(await axeViolations(container)).toEqual([])
    }
  })
})
