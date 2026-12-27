import { fireEvent, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { render as baseRender } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactElement } from 'react'
import { searchFor } from '@/test/search'
import { pickDay } from '@/test/pick-day'
import { Link, MemoryRouter, Route, Routes, useLocation, useParams } from 'react-router-dom'
import { LocationProbe } from '@/features/platform/location-probe'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { setViewport } from '@/test/viewport'
import { makeRun } from '@/features/backups/test-data'
import { dateFilterInstant } from '@/features/backups/presentation'
import type { BackupRunFilters, BackupRunPage } from '@/features/backups/types'
import { BackupsPage } from './backups-page'
import { BackupDetailPage } from './backup-detail-page'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota, noPlanQuota } from '@/features/storage/test-data'

const pick = async (name: string, option: string) => {
  await userEvent.click(screen.getAllByRole('button', { name: new RegExp(`^${name}`) })[0]!)
  await userEvent.click(await screen.findByRole('button', { name: option }))
}
const render = (ui: ReactElement) => baseRender(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{ui}</QueryClientProvider>)


const state = vi.hoisted(() => ({
  filters: [] as BackupRunFilters[],
  page: undefined as BackupRunPage | undefined,
}))
vi.mock('@tanstack/react-query', async importOriginal => ({ ...await importOriginal<typeof import('@tanstack/react-query')>(), useQueryClient: () => ({ refetchQueries: vi.fn() }) }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backups/use-history-page', () => ({ useHistoryPage: (args: { runFilters: BackupRunFilters; page: number; pageSize: number; includeBackups: boolean; includeRestores: boolean }) => { state.filters.push(args.runFilters); const base = state.page?.items ?? []; const total = state.page?.totalCount ?? 0; const prefix = args.includeBackups && args.includeRestores && args.page > 1 ? Math.min(args.page * args.pageSize, total) : 0; const runs = prefix > base.length && base.length ? Array.from({ length: prefix }, (_, i) => ({ ...base[i % base.length]!, id: `${base[i % base.length]!.id}-${i}` })) : base; return { data: { runs, restores: [], runsTotal: total, restoresTotal: 0 }, isPending: false, isFetching: false, error: null, refetch: vi.fn() } } }))
vi.mock('@/features/backup-jobs/hooks', () => ({ useBackupJobs: () => ({ data: [{ id: 'job-id', name: 'Günlük SQL yedeği' }, { id: 'old-job', name: 'Eski iş', archivedAt: '2026-10-01T00:00:00Z' }], isPending: false, error: null }) }))
vi.mock('./backup-detail-page', () => ({ BackupDetailPage: () => { const { id } = useParams(); const { search } = useLocation(); return <div><p>detail {id}</p><Link to={`/backup-runs${search}`}>Geçmişe dön</Link></div> } }))
vi.mock('@/features/agents/hooks', () => ({ useAgents: () => ({ data: [{ agentId: 'agent-id', hostName: 'SQL ajanı' }], isPending: false, error: null }) }))
vi.mock('@/features/storage/api')

beforeEach(() => {
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  setFeatureFlags({ sizeAnomaly: true })
  state.filters = []
  state.page = { items: [makeRun()], totalCount: 60, page: 1, pageSize: 25 }
})

describe('run history filters and pagination', () => {
  it('names the backup history table and has no accessibility violations', async () => {
    const { container } = render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.getByRole('table', { name: /^Yedeklemeler/ })).toBeInTheDocument()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })

  it('shows anomaly and signed comparison beside success while normal runs have no warning badge', () => {
    state.page = { items: [makeRun({ status: 'Succeeded', isSizeAnomaly: true, sizeAnomalyStatus: 'SizeAnomalyWarning', sizeAnomalyBaselineBytes: 5_000_000_000, sizeAnomalyDeviationRatio: 2 }),
      makeRun({ id: 'normal-run', status: 'Succeeded', sizeAnomalyStatus: 'Normal', sizeAnomalyBaselineBytes: 5_000_000_000, sizeAnomalyDeviationRatio: 0.05 })], totalCount: 2, page: 1, pageSize: 25 }
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    const rows = screen.getAllByRole('row').slice(1); const warningRow = rows[0]!, normalRow = rows[1]!
    expect(within(warningRow).getByText('Boyut anomalisi')).toBeInTheDocument()
    expect(within(warningRow).getByText('Başarılı')).toBeInTheDocument()
    expect(within(normalRow).getByText('Başarılı')).toBeInTheDocument()
    expect(within(normalRow).queryByText('Boyut anomalisi')).not.toBeInTheDocument()
    expect(within(warningRow).getByText(/Geçmiş ortalama: 5 GB/)).toHaveTextContent('+%200')
    expect(within(normalRow).getByText(/Geçmiş ortalama: 5 GB/)).toHaveTextContent('+%5')
  })

  it.each([
    ['DeletePending', 'Silme bekliyor'],
    ['DeleteFailed', 'Silme başarısız'],
    ['Deleted', 'Silindi'],
    ['Available', null],
  ])('shows the backup file size on a successful run %s, with copy and retention facts left to the detail sheet', (stateName, _note) => {
    const run = makeRun({ status: 'Succeeded' })
    run.attempts[0]!.artifacts = [{
      id: 'artifact-id', sizeBytes: 2_000_000_000, sourceChecksum: '', artifactChecksum: '', checksumAlgorithm: '',
      createdAt: '2026-10-06T10:00:00Z', replicas: [], backupType: 'Full', cancelDeleteAllowed: false, state: stateName, acceptedAt: null,
      retentionExpiresAt: '2026-12-01T12:00:00Z', retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
      runId: run.id, jobId: run.jobId, attemptId: run.attempts[0]!.id,
      replication: { requiredVerifiedReplicas: 1, verifiedReplicas: 2, destinationCount: 2, status: 'Healthy', policySatisfied: true, destinations: [] },
    }]
    state.page = { items: [run], totalCount: 1, page: 1, pageSize: 25 }
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    const row = within(screen.getAllByRole('row')[1]!)
    expect(row.getByText('2 GB')).toBeInTheDocument()
    expect(row.queryByText(/doğrulanmış kopya/)).not.toBeInTheDocument()
    expect(row.queryByText(/Saklama sonu:/)).not.toBeInTheDocument()
    expect(row.queryByText('Silme bekliyor')).not.toBeInTheDocument()
    expect(row.queryByText('Silme başarısız')).not.toBeInTheDocument()
    expect(row.queryByText('Silindi')).not.toBeInTheDocument()
  })

  it('submits all filters to query hook, resets page on change, and clears filters', async () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.getAllByRole('button', { name: /^Durum/ })[0]).toBeVisible()
    expect(screen.queryByLabelText('Tetikleyici')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(state.filters.at(-1)?.page).toBe(2)
    await pick('Durum', 'Başarısız')
    await userEvent.click(screen.getAllByRole('button', { name: /^İş/ })[0]!)
    await userEvent.click((await screen.findAllByRole('button', { name: 'Günlük SQL yedeği' })).at(-1)!)
    await pick('Yedekleme bilgisayarı', 'SQL ajanı')
    await pickDay('Oluşturulma başlangıcı', '2026-10-01', /^1 Ekim 2026/)
    await pickDay('Oluşturulma sonu', '2026-10-06', /^6 Ekim 2026/)
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, status: 'Failed', jobId: 'job-id', agentId: 'agent-id', from: dateFilterInstant('2026-10-01'), to: dateFilterInstant('2026-10-06', true) })
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('Tarih aralığı')
  })

  it('shows time, job, computer, kind, result, size and duration, with the job opening the run and no raw ids', () => {
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    for (const name of ['Tarih', 'Başlık', 'Bilgisayar', 'Tür', 'Durum', 'Boyut', 'Süre']) {
      expect(screen.getByRole('columnheader', { name })).toBeInTheDocument()
    }
    expect(screen.getAllByRole('columnheader')).toHaveLength(7)
    const row = within(screen.getAllByRole('row')[1]!)
    expect(row.getByRole('button', { name: 'Günlük SQL yedeği' })).toBeInTheDocument()
    expect(row.getByText('Çalışıyor')).toBeInTheDocument()
    expect(row.getByText('Yedekleme')).toBeInTheDocument()
    expect(row.getByText('SQL ajanı')).toBeInTheDocument()
    expect(screen.getAllByRole('row')[1]!.querySelector('time')?.textContent).toMatch(/\d{1,2} Eki 2026 \d{2}:\d{2}/)
    expect(screen.getAllByRole('row')[1]!.querySelector('time')?.getAttribute('title')).toBeNull()
    expect(screen.queryByText('job-id')).not.toBeInTheDocument()
    expect(screen.queryByText('agent-id')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Önceki' })).toBeDisabled()
  })

  it('keeps trigger, planned time, attempt counts and replication out of the list', () => {
    state.page = { items: [makeRun({ status: 'Succeeded', scheduledFor: '2026-10-06T09:59:00Z', replication: { requiredVerifiedReplicas: 2, verifiedReplicas: 1, destinationCount: 3, status: 'InsufficientReplicas', policySatisfied: false, destinations: [] } })], totalCount: 1, page: 1, pageSize: 25 }
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.queryByRole('columnheader', { name: 'Tetikleyici' })).not.toBeInTheDocument()
    expect(screen.queryByRole('cell', { name: /Elle başlatıldı/ })).not.toBeInTheDocument()
    expect(screen.queryByText(/Planlanan/)).not.toBeInTheDocument()
    expect(screen.queryByText(/Deneme 1 \/ 3/)).not.toBeInTheDocument()
    expect(screen.queryByText('Doğrulanmış kopya sayısı yetersiz')).not.toBeInTheDocument()
    expect(screen.queryByText('Uygulama · SQL ajanı')).not.toBeInTheDocument()
  })

  it('on a phone shows each entry as a card with the job, result, time and duration', () => {
    setViewport(false)
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    const card = within(screen.getByRole('listitem'))
    expect(card.getByRole('button', { name: 'Günlük SQL yedeği' })).toBeInTheDocument()
    expect(card.getByText('Çalışıyor')).toBeInTheDocument()
    expect(card.getAllByRole('term').map((term) => term.textContent)).toEqual(['Tarih', 'Bilgisayar', 'Tür', 'Boyut', 'Süre'])
  })

  it('on a phone clears an empty filtered history from its filters and restores the first-run action', async () => {
    setViewport(false)
    state.page = { items: [], totalCount: 0, page: 1, pageSize: 25 }
    render(<MemoryRouter initialEntries={['/backup-runs?status=Failed']}><BackupsPage /><LocationProbe /></MemoryRouter>)
    expect(screen.queryByRole('combobox', { name: 'Durum' })).not.toBeInTheDocument()
    expect(screen.queryByRole('link', { name: /yedekleme işlerine/i })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/backup-runs$/)
    expect(screen.getByRole('link', { name: /yedekleme işlerine/i })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })
})

describe('size anomaly feature off', () => {
  it('shows no anomaly badge or comparison', () => {
    setFeatureFlags({})
    state.page = { items: [makeRun({ status: 'Succeeded', isSizeAnomaly: true, sizeAnomalyStatus: 'SizeAnomalyWarning', sizeAnomalyBaselineBytes: 5_000_000_000, sizeAnomalyDeviationRatio: 2 })], totalCount: 1, page: 1, pageSize: 25 }
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(screen.queryByText('Boyut anomalisi')).not.toBeInTheDocument()
    expect(screen.queryByText(/Geçmiş ortalama/)).not.toBeInTheDocument()
  })
})

describe('run history URL state', () => {
  const mountAt = (url: string) => render(<MemoryRouter initialEntries={[url]}><BackupsPage /><LocationProbe /></MemoryRouter>)

  it.each([['Failed', 'Başarısız'], ['Succeeded', 'Başarılı']])('a dashboard link with status=%s filters the list and shows the filter', (status, label) => {
    mountAt(`/?status=${status}`)
    expect(state.filters.at(-1)).toMatchObject({ status, page: 1 })
    expect(screen.getAllByRole('button', { name: /^Durum/ })[0]).toHaveTextContent(label)
    expect(screen.getAllByRole('button', { name: 'Filtreleri temizle' })).toHaveLength(1)
  })

  it('a job link filters the history and date and page filters survive a reload', () => {
    mountAt('/?jobId=job-id&agentId=agent-id&trigger=Retry&from=2026-10-01&to=2026-10-06&page=2')
    expect(state.filters.at(-1)).toEqual({ page: 2, pageSize: 25, jobId: 'job-id', agentId: 'agent-id', from: dateFilterInstant('2026-10-01'), to: dateFilterInstant('2026-10-06', true) })
    expect(screen.getAllByRole('button', { name: /^İş/ })[0]).toHaveTextContent('Günlük SQL yedeği')
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('1 Eki 2026 - 6 Eki 2026')
  })

  it('ignores a status, trigger or date that is not a real value instead of sending it to the server', () => {
    mountAt('/?status=Nonsense&trigger=Nope&from=yesterday&page=-3')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })

  it.each([
    '2026-02-31', '2026-02-29', '1900-02-29', '2026-04-31',
    '2026-13-01', '2026-00-01', '2026-01-00', '2026-01-32',
    '2026-2-01', '2026-02-1', '2026-02-01T00:00:00Z', ' 2026-02-01', 'not-a-date',
  ])('ignores invalid URL day %s in both date filters', (day) => {
    mountAt(`/?from=${encodeURIComponent(day)}&to=${encodeURIComponent(day)}`)
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent('Tarih aralığı')
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })

  it.each(['2024-02-29', '2000-02-29'])('uses valid leap day %s from the URL without changing the calendar day', (day) => {
    mountAt(`/?from=${day}&to=${day}`)
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, from: dateFilterInstant(day), to: dateFilterInstant(day, true) })
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toHaveTextContent(day.slice(0, 4) === '2000' ? '29 Şub 2000 - 29 Şub 2000' : '29 Şub 2024 - 29 Şub 2024')
  })

  it('writes every filter and page change to the URL; changing a filter drops the page and clearing empties the URL', async () => {
    mountAt('/')
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(screen.getByTestId('location')).toHaveTextContent('/?page=2')
    await pick('Durum', 'Başarısız')
    expect(screen.getByTestId('location')).toHaveTextContent('/?status=Failed')
    await pickDay('Oluşturulma başlangıcı', '2026-10-01', /^1 Ekim 2026/)
    expect(screen.getByTestId('location')).toHaveTextContent('/?status=Failed&from=2026-10-01')
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/)
  })
})

describe('run history search, sorting and paging', () => {
  const mountAt = (url: string) => render(<MemoryRouter initialEntries={[url]}><BackupsPage /><LocationProbe /></MemoryRouter>)
  const header = (name: string) => screen.getByRole('columnheader', { name })
  const location = () => screen.getByTestId('location')
  const sortHeaders = ['Başlık', 'Durum', 'Boyut', 'Süre']

  it('asks for the newest runs first without sending a sort, and shows that order on the Tarih column', () => {
    mountAt('/')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(header('Tarih')).toHaveAttribute('aria-sort', 'descending')
    for (const name of sortHeaders) expect(header(name)).toHaveAttribute('aria-sort', 'none')
  })

  it('on a phone the Sırala select shows the real default order', () => {
    setViewport(false)
    mountAt('/')
    expect(screen.getByRole('combobox', { name: 'Sırala' })).toHaveTextContent('Tarih, azalan')
  })

  it.each([
    ['Başlık', 'jobName', 'asc'],
    ['Durum', 'status', 'asc'],
    ['Boyut', 'size', 'asc'],
    ['Süre', 'duration', 'asc'],
  ])('the %s header sorts by %s, %s first, and the next click reverses it', (name, field, first) => {
    mountAt('/?page=2')
    fireEvent.click(within(header(name)).getByRole('button'))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, sort: field, dir: first })
    expect(header(name)).toHaveAttribute('aria-sort', first === 'asc' ? 'ascending' : 'descending')
    expect(location()).toHaveTextContent(`/?sort=${field}&dir=${first}`)
    fireEvent.click(within(header(name)).getByRole('button'))
    expect(state.filters.at(-1)).toMatchObject({ sort: field, dir: first === 'asc' ? 'desc' : 'asc' })
    expect(header(name)).toHaveAttribute('aria-sort', first === 'asc' ? 'descending' : 'ascending')
  })

  it('the Tarih header sorts by the creation time it shows', () => {
    mountAt('/')
    fireEvent.click(within(header('Tarih')).getByRole('button'))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, sort: 'createdAt', dir: 'asc' })
  })

  it('searches the runs, keeps the filters and goes back to the first page', () => {
    mountAt('/?status=Failed&page=2')
    searchFor(screen.getByRole('searchbox', { name: 'Ara' }), 'günlük')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, status: 'Failed', search: 'günlük' })
    expect(location()).toHaveTextContent(/^\/\?status=Failed&search=g%C3%BCnl%C3%BCk$/)
  })

  it('sends the search trimmed and not at all when it is blank', () => {
    mountAt('/')
    const box = screen.getByRole('searchbox', { name: 'Ara' })
    searchFor(box, '  sql  ')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, search: 'sql' })
    searchFor(box, '   ')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
  })

  it('restores the search, the sort and the page from the URL', () => {
    mountAt('/?search=sql&status=Succeeded&sort=duration&dir=asc&page=3')
    expect(state.filters.at(-1)).toEqual({ page: 3, pageSize: 25, search: 'sql', status: 'Succeeded', sort: 'duration', dir: 'asc' })
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('sql')
    expect(header('Süre')).toHaveAttribute('aria-sort', 'ascending')
  })

  it('a direction alone in the URL sorts the default field and an unknown sort is ignored', () => {
    mountAt('/?sort=password&dir=sideways')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25 })
    expect(header('Tarih')).toHaveAttribute('aria-sort', 'descending')
    for (const name of sortHeaders) expect(header(name)).toHaveAttribute('aria-sort', 'none')
  })

  it('a link with the creation sort keeps working', () => {
    mountAt('/?sort=createdAt&dir=asc')
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, sort: 'createdAt', dir: 'asc' })
  })

  it('pages with the search and sort in place, and a new sort goes back to page 1', () => {
    mountAt('/?search=sql&sort=size&dir=desc')
    fireEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(state.filters.at(-1)).toEqual({ page: 2, pageSize: 25, search: 'sql', sort: 'size', dir: 'desc' })
    expect(location()).toHaveTextContent('search=sql&sort=size&dir=desc&page=2')
    fireEvent.click(within(header('Süre')).getByRole('button'))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, search: 'sql', sort: 'duration', dir: 'asc' })
  })

  it('says nothing matched the search and clears it, keeping the sort', () => {
    state.page = { items: [], totalCount: 0, page: 1, pageSize: 25 }
    mountAt('/?search=yok&sort=duration&dir=asc')
    expect(screen.getByText('Bu filtrelere uygun yedekleme denemesi bulunamadı.')).toBeInTheDocument()
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /^Tarih aralığı/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Sütunlar' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(state.filters.at(-1)).toEqual({ page: 1, pageSize: 25, sort: 'duration', dir: 'asc' })
    expect(location()).toHaveTextContent(/^\/\?sort=duration&dir=asc$/)
  })
})

describe('history detail navigation', () => {
  const mountRun = (url: string) => render(<MemoryRouter initialEntries={[url]}><Routes><Route path="/backup-runs" element={<BackupsPage />} /><Route path="/backup-runs/:id" element={<BackupDetailPage />} /><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>)

  it('opens the detail on its own URL without the list', () => {
    mountRun('/backup-runs/run-id?status=Succeeded')
    expect(screen.getByText('detail run-id')).toBeInTheDocument()
    expect(screen.queryByRole('columnheader', { name: 'Tarih' })).not.toBeInTheDocument()
  })

  it('keeps the filters through list, detail and Back', async () => {
    mountRun('/backup-runs?status=Succeeded&page=2')
    await userEvent.click(screen.getAllByRole('button', { name: 'Günlük SQL yedeği' })[0]!)
    expect(screen.getByText(/detail run-id/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('link', { name: 'Geçmişe dön' }))
    expect(state.filters.at(-1)).toMatchObject({ status: 'Succeeded', page: 2 })
  })

  it('lists an archived job in the job filter with a removed suffix', async () => {
    mountRun('/backup-runs')
    await userEvent.click(screen.getAllByRole('button', { name: /^İş/ })[0]!)
    expect(await screen.findByRole('button', { name: 'Eski iş (kaldırıldı)' })).toBeInTheDocument()
  })
})

describe('plan access', () => {
  it('shows the no-plan notice but still lists and opens existing backups', async () => {
    vi.mocked(getTenantStorageQuota).mockResolvedValue(noPlanQuota())
    render(<MemoryRouter initialEntries={['/backup-runs']}><Routes><Route path="/backup-runs" element={<BackupsPage />} /><Route path="/tenants/:tenantId/backup-runs/:id" element={<BackupDetailPage />} /></Routes></MemoryRouter>)
    expect(await screen.findByText('Bu çalışma alanına plan atanmadı')).toBeVisible()
    await userEvent.click(screen.getAllByRole('button', { name: 'Günlük SQL yedeği' })[0]!)
    expect(screen.getByText('detail run-id')).toBeInTheDocument()
  })

  it('shows a failed quota request as an error, never as no plan', async () => {
    vi.mocked(getTenantStorageQuota).mockRejectedValue(new Error('down'))
    render(<MemoryRouter><BackupsPage /></MemoryRouter>)
    expect(await screen.findByText('Plan bilgisi alınamadı')).toBeVisible()
    expect(screen.queryByText('Bu çalışma alanına plan atanmadı')).not.toBeInTheDocument()
  })
})
it('shows the skipped-files warning badge on the backups list with no accessibility violations', async () => {
  state.page = { items: [makeRun({ status: 'Succeeded', skippedFiles: { count: 2, items: [] } })], totalCount: 1, page: 1, pageSize: 25 }
  const view = render(<MemoryRouter><BackupsPage /></MemoryRouter>)
  expect(await screen.findByText('Uyarılı')).toBeInTheDocument()
  expect(screen.getByText('2 dosya alınamadı')).toBeInTheDocument()
  expect((await axe.run(view.container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
})
