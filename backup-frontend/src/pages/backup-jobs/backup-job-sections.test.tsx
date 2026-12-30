import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import axe from 'axe-core'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { BackupJobDetailPage } from './backup-job-detail-page'
import { changeBackupPlan, changeBackupRetention, getBackupJob, getBackupJobHealth, getBackupJobs, getHealthTimeline, saveBackupJob } from '@/features/backup-jobs/api'
import { healthyJobHealth, savedJob } from '@/features/backup-jobs/test-fixtures'
import { getAgents } from '@/features/agents/api'
import { getBandwidthProfiles, getUploadBandwidth, setUploadBandwidth } from '@/features/upload-bandwidth/api'
import { getBackups } from '@/features/backups/api'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection } from '@/features/storage-connections/test-fixtures'
import { engineLabels } from '@/features/discovery/status'
import type { BackupJob, Schedule } from '@/features/backup-jobs/types'
import { setViewport } from '@/test/viewport'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'
import { axeViolations } from '@/test/axe'
import { formatDateTime } from '@/lib/format'

import { ApiError } from '@/lib/api/client'
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/backup-jobs/api')
vi.mock('@/features/agents/api')
vi.mock('@/features/upload-bandwidth/api')
vi.mock('@/features/backups/api')
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/file-browsing/hooks', () => ({ useFileBrowse: vi.fn(() => ({ isPending: false, error: null, refetch: vi.fn(), data: { status: 'completed', entries: [
  { name: 'Docs', relativePath: 'docs', isDirectory: true, fullPath: '/docs' },
  { name: 'Customerfiles', relativePath: 'customerfiles', isDirectory: true, fullPath: '/customerfiles' },
  { name: 'a', relativePath: 'a', isDirectory: false },
  { name: 'b', relativePath: 'b', isDirectory: false },
  { name: 'c', relativePath: 'c', isDirectory: false },
] } })), useCreateFileBrowseDirectory: vi.fn(() => ({ isPending: false, mutate: vi.fn() })) }))

const job = savedJob
const other = { ...job, id: 'job-b', name: 'Satış' } as BackupJob
const withConfiguration = (patch: Partial<BackupJob['configuration']>, rest: Partial<BackupJob> = {}) => ({ ...job, ...rest, configuration: { ...job.configuration, ...patch } }) as BackupJob
const full = (target: BackupJob = job) => target.plan!.entries.find(entry => entry.backupType === 'Full')!
const withPlan = (patch: Partial<Schedule>): NonNullable<BackupJob['plan']> => ({ entries: [{ ...full(), schedule: { ...full().schedule, ...patch } }] })

function mount(jobs: BackupJob[] = [job, other], entry = '/tenants/tenant-a/backup-jobs/job-a') {
  vi.mocked(getBackupJobs).mockResolvedValue(jobs)
  vi.mocked(getBackupJob).mockResolvedValue({ ...jobs[0]!, version: '10' })
  const router = createMemoryRouter([{ path: '/tenants/:tenantId/backup-jobs/:id', element: <BackupJobDetailPage /> }, { path: '/tenants/:tenantId/backup-jobs', element: <p>jobs list</p> }], { initialEntries: [entry] })
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><RouterProvider router={router} /></QueryClientProvider>)
  return router
}
const change = async (section: string) => fireEvent.click(await screen.findByRole('button', { name: `Değiştir: ${section}` }))
const sentBody = () => vi.mocked(saveBackupJob).mock.calls.at(-1)![1]
const sentPlan = () => vi.mocked(changeBackupPlan).mock.calls.at(-1)![2]
const save = () => fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getBackupJobHealth).mockResolvedValue(healthyJobHealth)
  vi.mocked(getHealthTimeline).mockResolvedValue({ timeZone: 'UTC', jobs: [] })
  vi.mocked(getAgents).mockResolvedValue([{ agentId: 'agent-a', hostName: 'Ofis', connectivity: 'online', operationalStatus: 'Online', platform: 'Linux', capabilities: [{ identifier: 'file-system.browse', support: 'Supported' }] }] as never)
  vi.mocked(getBackups).mockResolvedValue({ items: [], totalCount: 1, page: 1, pageSize: 1 })
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(saveBackupJob).mockResolvedValue(job)
  vi.mocked(changeBackupPlan).mockResolvedValue(job)
  vi.mocked(changeBackupRetention).mockResolvedValue(job)
  vi.mocked(getBandwidthProfiles).mockResolvedValue([])
  vi.mocked(getUploadBandwidth).mockResolvedValue({ tenant: null, agents: [], jobs: [], minimumBytesPerSecond: 1, maximumBytesPerSecond: 1e9 } as never)
})

describe('editing a section in place', () => {
  it('names the destination in the settings row', async () => {
    mount()
    await screen.findByRole('heading', { name: 'İş ayarları' })
    expect((await screen.findAllByRole('listitem')).length).toBeGreaterThan(0)
    expect(document.body).not.toHaveTextContent('[object Object]')
  })

  it('turns only that section into a form; Vazgeç drops the change', async () => {
    mount()
    await change('Zamanlama')
    expect(screen.getAllByRole('form')).toHaveLength(1)
    expect(screen.getByRole('form', { name: 'Zamanlama' })).toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(screen.getByLabelText('Saat')).toHaveValue('08:00')
    fireEvent.click(await screen.findByRole('button', { name: 'Değişiklikleri at' }))
    await waitFor(() => expect(screen.queryByRole('form')).not.toBeInTheDocument())
    expect(screen.getByText(/Her gün 02:00/)).toBeInTheDocument()
    expect(changeBackupPlan).not.toHaveBeenCalled()
  })

  it('keeps heading levels in order while editing', async () => {
    mount()
    await change('Zamanlama')
    expect(screen.getByRole('heading', { level: 2, name: 'Zamanlama' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { level: 3 })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Şimdi yedekle' })).not.toBeInTheDocument()
    expect(await screen.findByText('Güncel')).toBeInTheDocument()
  })

  it('keeps what somebody else saved in another setting', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    vi.mocked(getBackupJob).mockResolvedValue(withConfiguration({ host: 'sql09' }, { retention: { ...job.retention!, keepForSeconds: 86400 } }))
    save()
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalledTimes(1))
    expect(saveBackupJob).not.toHaveBeenCalled()
    expect(changeBackupRetention).not.toHaveBeenCalled()
  })

  it('puts only its own fields on the job as the server has it now', async () => {
    mount()
    await change('Kaynak')
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'Yeni ad' } })
    vi.mocked(getBackupJob).mockResolvedValue(withConfiguration({ encryptionPolicy: 'Off' }))
    save()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.encryptionPolicy).toBe('Off')
    expect(sentBody().plan).toBeUndefined()
    expect(sentBody().retention).toBeUndefined()
  })

  it('says so and keeps the input when somebody else changed the same setting', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    vi.mocked(getBackupJob).mockResolvedValue(withConfiguration({}, { plan: withPlan({ cronExpression: '0 5 * * *' }) }))
    save()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')
    expect(screen.getByLabelText('Saat')).toHaveValue('08:00')
    expect(changeBackupPlan).not.toHaveBeenCalled()
  })
  it('says so and keeps the input when the server rejects a stale version', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    vi.mocked(changeBackupPlan).mockRejectedValueOnce(new ApiError(409, { error: 'setting_changed' }))
    save()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')
    expect(screen.getByLabelText('Saat')).toHaveValue('08:00')
    expect(changeBackupPlan).toHaveBeenCalledWith('tenant-a', 'job-a', expect.anything(), '10')
  })

  it('clears the save error when the field is fixed', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    vi.mocked(changeBackupPlan).mockRejectedValueOnce(new ApiError(400, { error: 'invalid_request', field: 'cronExpression', code: 'invalid_value' }))
    save()
    expect(await screen.findByText('İş kaydedilemedi')).toBeVisible()
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '09:00' } })
    expect(screen.queryByText('İş kaydedilemedi')).not.toBeInTheDocument()
  })

  it('names the bandwidth profile in the speed limit row and disables Kaydet when the window gets narrow', async () => {
    vi.mocked(getBandwidthProfiles).mockResolvedValue([{ id: 'p1', name: 'Gece' }] as never)
    vi.mocked(getUploadBandwidth).mockResolvedValue({ jobs: [{ jobId: 'job-a', bytesPerSecond: null, profileId: 'p1' }] } as never)
    mount()
    expect(await screen.findByText(/Atanan profil: Gece/)).toBeInTheDocument()
    await change('Zamanlama')
    setViewport(false)
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeDisabled()
  })

  it('does not overwrite a speed limit that somebody else changed while the dialog was open', async () => {
    mount()
    await change('Yükleme hızı sınırı')
    fireEvent.click(await screen.findByRole('button', { name: /^Düzenle/ }))
    fireEvent.click(await screen.findByLabelText('Sınırsız (sınır yok)'))
    fireEvent.change(screen.getByLabelText('Hız sınırı'), { target: { value: '50' } })
    vi.mocked(getUploadBandwidth).mockResolvedValue({ jobs: [{ jobId: 'job-a', bytesPerSecond: 999 }], minimumBytesPerSecond: 1, maximumBytesPerSecond: 1e9 } as never)
    save()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')
    expect(screen.getByLabelText('Hız sınırı')).toHaveValue('50')
    expect(setUploadBandwidth).not.toHaveBeenCalled()
  })
  it('says so and keeps the speed limit when the server rejects a stale version', async () => {
    mount()
    await change('Yükleme hızı sınırı')
    fireEvent.click(await screen.findByRole('button', { name: /^Düzenle/ }))
    fireEvent.click(await screen.findByLabelText('Sınırsız (sınır yok)'))
    fireEvent.change(screen.getByLabelText('Hız sınırı'), { target: { value: '50' } })
    vi.mocked(setUploadBandwidth).mockRejectedValueOnce(new ApiError(409, { error: 'setting_changed' }))
    save()
    expect(await screen.findByRole('alert')).toHaveTextContent('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')
    expect(screen.getByLabelText('Hız sınırı')).toHaveValue('50')
    expect(setUploadBandwidth).toHaveBeenCalledWith('tenant-a', { scope: 'job', id: 'job-a' }, 6_250_000, '10')
  })

  it('marks a switched-off job and drops edit= from the address after saving', async () => {
    const router = mount([withConfiguration({}, { enabled: false, agentRevoked: true })], '/tenants/tenant-a/backup-jobs/job-a?edit=source')
    await screen.findByLabelText('İş adı')
    expect(await screen.findByText('Devre dışı')).toBeInTheDocument()
    fireEvent.change(await screen.findByLabelText('İş adı'), { target: { value: 'Yeni ad' } })
    save()
    await waitFor(() => expect(router.state.location.search).toBe(''))
  })

  it('saves with one PUT and returns to reading', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalledTimes(1))
    expect(vi.mocked(changeBackupPlan).mock.calls[0]!.slice(0, 2)).toEqual(['tenant-a', 'job-a'])
    expect(saveBackupJob).not.toHaveBeenCalled()
    await waitFor(() => expect(screen.queryByRole('form')).not.toBeInTheDocument())
  })
  it('warns on beforeunload only while the inline edit is dirty', async () => {
    const unload = () => {
      const event = new Event('beforeunload', { cancelable: true })
      window.dispatchEvent(event)
      return event.defaultPrevented
    }
    mount()
    await change('Zamanlama')
    expect(unload()).toBe(false)
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    expect(unload()).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalledTimes(1))
    expect(unload()).toBe(false)
  })

  it('sends the job\'s own time zone, not the browser\'s, when the schedule changes', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalled())
    expect(sentPlan().entries[0]?.schedule).toMatchObject({ cronExpression: '0 8 * * *', timeZone: 'Europe/Berlin' })
  })

  it('shows the next saved run in local time like the rest of the app', async () => {
    mount([withConfiguration({}, { plan: withPlan({ nextOccurrenceAt: '2026-12-16T23:00:00Z' }) })])
    await change('Zamanlama')
    expect(screen.getByText(`Sonraki: ${formatDateTime('2026-12-16T23:00:00Z')}`)).toBeInTheDocument()
  })

  it('keeps a non-Istanbul custom cron and its zone when saved untouched', async () => {
    mount([withConfiguration({}, { plan: withPlan({ cronExpression: '0 8,20 * * *' }) })])
    await change('Zamanlama')
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalled())
    expect(sentPlan().entries[0]?.schedule).toMatchObject({ cronExpression: '0 8,20 * * *', timeZone: 'Europe/Berlin' })
  })

  it('saves an hourly interval, then disables the schedule with the switch', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.click(screen.getByRole('button', { name: 'Saat aralığıyla' }))
    fireEvent.click(screen.getByRole('button', { name: 'Her 6 saat' }))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalledTimes(1))
    expect(sentPlan().entries[0]?.schedule).toMatchObject({ cronExpression: '0 2,8,14,20 * * *', timeZone: 'Europe/Berlin' })
    await change('Zamanlama')
    fireEvent.click(screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' }))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupPlan).toHaveBeenCalledTimes(2))
    expect(sentPlan().entries[0]?.schedule.enabled).toBe(false)
  })
  it('shows a one-line description for the backup type and a described switch row after a divider', async () => {
    mount()
    await change('Zamanlama')
    expect(screen.getByText('Yedeklerin ne zaman alınacağını belirleyin.')).toBeInTheDocument()
    expect(screen.getByText('Veritabanının tamamını alır; diğer yedeklerin temelidir.')).toBeInTheDocument()
    const sw = screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' })
    const row = sw.closest('div.flex') as HTMLElement
    expect(row).toHaveClass('border-t')
    expect(within(row).getByText('Zamanlama etkin')).toBeInTheDocument()
    expect(within(row).getByText(/yalnızca elle/)).toBeInTheDocument()
  })
  it('describes the switch per backup type: only Full can be started manually when off', async () => {
    const schedule = job.plan!.entries[0]!.schedule
    const allTypes = { ...job, plan: { entries: [
      ...job.plan!.entries,
      { backupType: 'Differential', schedule },
      { backupType: 'TransactionLog', schedule },
    ] } } as BackupJob
    mount([allTypes, other])
    await change('Zamanlama')
    const description = (label: string, expected: string, typeDescription?: string) => {
      const opener = screen.queryByRole('button', { name: `Değiştir - ${label}` })
      if (opener) fireEvent.click(opener)
      const sw = screen.getByRole('switch', { name: `${label} zamanlaması etkin` })
      const describedId = sw.getAttribute('aria-describedby')
      expect(describedId ? document.getElementById(describedId)?.textContent : sw.closest('div.flex')?.textContent).toContain(expected)
      if (typeDescription) expect(screen.getByText(typeDescription)).toBeInTheDocument()
      const closer = screen.queryByRole('button', { name: `Tamam - ${label}` })
      if (closer) fireEvent.click(closer)
    }
    description('Tam yedek', 'Tam yedek zamanlaması zincir için zorunlu.', 'Veritabanının tamamını alır; diğer yedeklerin temelidir.')
    description('Fark yedeği', 'Kapalıysa bu yedek türü alınmaz.', 'Son tam yedekten sonra değişen verileri alır; tam yedekten küçüktür ve daha hızlı alınır.')
    description('İşlem günlüğü yedeği', 'Kapalıysa bu yedek türü alınmaz.', 'İşlem günlüğündeki değişiklikleri alır; kesintisiz geri yüklemeyi sağlar.')
    const result = await axe.run(document.body, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })

  it('shows the inline error and blocks the save when selected days has no day', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.click(screen.getByRole('button', { name: 'Seçili günler' }))
    for (const chip of within(screen.getByRole('group', { name: 'Günler' })).getAllByRole('button')) fireEvent.click(chip)
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(screen.queryByText(/Sonraki çalışma/)).not.toBeInTheDocument()
    expect(await within(screen.getByRole('form', { name: 'Zamanlama' })).findByRole('alert')).toHaveTextContent('En az bir gün seçin.')
    expect(saveBackupJob).not.toHaveBeenCalled()
  })

  it.each([
    ['retryPolicy', (body: BackupJob) => body.retryPolicy, job.retryPolicy],
    ['overlapPolicy', (body: BackupJob) => body.overlapPolicy, job.overlapPolicy],
    ['storage prefix', (body: BackupJob) => body.configuration.storagePrefix, 'acme/erp'],
    ['staging reference', (body: BackupJob) => body.configuration.stagingReference, 'stage'],
    ['source site', (body: BackupJob) => body.configuration.sourceSite, 'ist'],
    ['copy-only flag', (body: BackupJob) => body.configuration.copyOnly, false],
    ['checksum policy', (body: BackupJob) => body.configuration.checksumPolicy, 'Preferred'],
    ['compression policy', (body: BackupJob) => body.configuration.compressionPolicy, 'Disabled'],
    ['host, port and login reference', (body: BackupJob) => [body.configuration.host, body.configuration.port, body.configuration.databaseCredentialReference, body.configuration.trustServerCertificate], ['sql01', 1433, 'cred-1', true]],
  ])('keeps the hidden %s as saved', async (_name, pick, expected) => {
    mount()
    await change('Kaynak')
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'Yeni ad' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().name).toBe('Yeni ad')
    expect(pick(sentBody() as BackupJob)).toEqual(expected)
  })

  it('sends a PostgreSQL job\'s saved copy-only value as it is', async () => {
    const otherEngine = Object.keys(engineLabels).find(engine => engine !== 'mssql')!
    mount([withConfiguration({ engine: otherEngine as never, copyOnly: true })])
    await change('Kaynak')
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'Yeni ad' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.copyOnly).toBe(true)
  })

  it('shows the computer and data type read-only and edits host, database, port and auth type', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    expect(form.getByText('Ofis')).toBeInTheDocument()
    expect(form.getByText('Veri türü')).toBeInTheDocument()
    expect(form.queryByRole('combobox')).not.toBeInTheDocument()
    fireEvent.change(form.getByLabelText(/^SQL Server ana/), { target: { value: 'sql02' } })
    fireEvent.change(form.getByLabelText('Veritabanı'), { target: { value: 'ERP2' } })
    fireEvent.change(form.getByLabelText('Bağlantı noktası'), { target: { value: '1500' } })
    fireEvent.click(form.getByLabelText(/Windows hesabıyla giriş yap/))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration).toMatchObject({ host: 'sql02', database: 'ERP2', port: 1500, integratedSecurity: true })
  })

  it('keeps malformed port text visible and blocks saving in the edit form', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    const port = form.getByRole('textbox', { name: 'Bağlantı noktası' })
    fireEvent.change(port, { target: { value: '14x3' } })
    expect(port).toHaveValue('14x3')
    expect(port).toHaveAttribute('inputmode', 'numeric')
    save()
    expect(port).toHaveAttribute('aria-invalid', 'true')
    expect(await screen.findByText('Bağlantı noktası 1 ile 65535 arasında bir tam sayı olmalı.')).toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
  })

  it('renders one port field and no duplicate ids in the source form', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    expect(form.getAllByRole('textbox', { name: 'Bağlantı noktası' })).toHaveLength(1)
    expect(await axeViolations(screen.getByRole('form', { name: 'Kaynak' }))).toEqual([])
  })

  it('resets certificate trust when the host is edited and lets it be chosen again', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    const trust = form.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' })
    expect(trust).toBeChecked()
    fireEvent.change(form.getByLabelText(/^SQL Server ana/), { target: { value: 'sql02' } })
    expect(trust).not.toBeChecked()
    save()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.trustServerCertificate).toBe(false)
  })

  it('saves a renewed certificate choice after editing the host', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    fireEvent.change(form.getByLabelText(/^SQL Server ana/), { target: { value: 'sql02' } })
    fireEvent.click(form.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' }))
    save()
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.trustServerCertificate).toBe(true)
  })

  it('shows certificate trust unchecked and disabled when a saved job has encryption off', async () => {
    mount([withConfiguration({ encrypt: false, trustServerCertificate: true })])
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    expect(form.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' })).not.toBeChecked()
    expect(form.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' })).toBeDisabled()
  })

  it('rejects an empty host and a missing login instead of saving', async () => {
    mount()
    await change('Kaynak')
    const form = within(screen.getByRole('form', { name: 'Kaynak' }))
    fireEvent.change(form.getByLabelText(/^SQL Server ana/), { target: { value: '' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByText('Veritabanı sunucusunun ana bilgisayar adını girin.')).toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
  })

  it('opens the source editor directly when the job page carries edit=source', async () => {
    mount([job], '/tenants/tenant-a/backup-jobs/job-a?edit=source')
    expect(await screen.findByRole('form', { name: 'Kaynak' })).toBeInTheDocument()
    expect(screen.getByLabelText('Veritabanı')).toHaveValue('ERP')
  })

  it('does not open the source editor from the link on a phone', async () => {
    setViewport(false)
    try {
      mount([job], '/tenants/tenant-a/backup-jobs/job-a?edit=source')
      await screen.findByRole('heading', { name: 'İş ayarları' })
      expect(screen.queryByRole('form', { name: 'Kaynak' })).not.toBeInTheDocument()
    } finally { setViewport(true) }
  })

  it('picks file source paths in the tree and rejects an empty selection', async () => {
    mount([withConfiguration({ engine: 'file-system', database: 'docs', files: { paths: ['a'], includes: ['**'], excludes: ['*.tmp'], symlinkPolicy: 'Skip' } })])
    await change('Kaynak')
    expect(screen.queryByRole('textbox', { name: 'Seçilen dosya ve klasörler' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Kaldır: a' }))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    expect(await screen.findByText('Yedeklenecek en az bir klasör veya dosya seçin.')).toBeInTheDocument()
    expect(saveBackupJob).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Aç: Docs klasörü' }))
    await userEvent.click((await screen.findAllByRole('checkbox', { name: 'b' })).at(0)!)
    await userEvent.click((await screen.findAllByRole('checkbox', { name: 'c' })).at(0)!)
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.files).toEqual({ paths: ['b', 'c'], includes: ['**'], excludes: ['*.tmp'], symlinkPolicy: 'Skip' })
  })

  it('picks the file source reference from the list of computer roots', async () => {
    mount([withConfiguration({ engine: 'file-system', database: 'docs', files: { paths: ['a'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' } })])
    await change('Kaynak')
    expect(screen.queryByLabelText('Dosya kaynağı referansı')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('combobox', { name: 'Kaynak klasörü' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Customerfiles' }))
    await userEvent.click(screen.getByRole('button', { name: 'Aç: Customerfiles klasörü' }))
    await userEvent.click((await screen.findAllByRole('checkbox', { name: 'a' })).at(0)!)
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalled())
    expect(sentBody().configuration.database).toBe('customerfiles')
  })
})

describe('retention and encryption', () => {
  it('lets an administrator change retention and says it applies to existing backups too', async () => {
    mount()
    await change('Saklama ve şifreleme')
    const note = 'Yeni süre mevcut yedeklere de uygulanır. Süreyi kısaltırsanız daha eski yedekler silinir.'
    expect(screen.queryByText(note)).not.toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('Saklama süresi'), { target: { value: String(90 * 86400) } })
    expect(screen.getByText(note)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupRetention).toHaveBeenCalled())
    expect(saveBackupJob).not.toHaveBeenCalled()
    expect(vi.mocked(changeBackupRetention).mock.calls[0]![2]).toMatchObject({ keepForSeconds: 90 * 86400, deleteGracePeriodSeconds: 600 })
  })

  it('shows a stored "Optional" as Açık and keeps Optional on the wire until the switch is flipped', async () => {
    mount()
    expect(await screen.findByText(/Şifreleme: Açık/)).toBeInTheDocument()
    expect(screen.queryByText('İsteğe bağlı')).not.toBeInTheDocument()
    await change('Saklama ve şifreleme')
    expect(screen.getByRole('switch', { name: 'Şifreleme: Açık' })).toBeChecked()
    fireEvent.change(screen.getByLabelText('Saklama süresi'), { target: { value: String(90 * 86400) } })
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(changeBackupRetention).toHaveBeenCalledTimes(1))
    expect(saveBackupJob).not.toHaveBeenCalled()
    await waitFor(() => expect(screen.queryByRole('form')).not.toBeInTheDocument())
    await change('Saklama ve şifreleme')
    const toggle = screen.getByRole('switch', { name: 'Şifreleme: Açık' })
    fireEvent.click(toggle)
    fireEvent.click(screen.getByRole('switch', { name: 'Şifreleme: Kapalı' }))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(sentBody().configuration.encryptionPolicy).toBe('Required')
  })

  it('suggests a recovery key without blocking when encryption is on', async () => {
    mount([withConfiguration({ encryptionPolicy: 'Off' })])
    await change('Saklama ve şifreleme')
    expect(screen.queryByRole('link', { name: 'Kurtarma anahtarı' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('switch', { name: 'Şifreleme: Kapalı' }))
    expect(screen.getByRole('link', { name: 'Kurtarma anahtarı' })).toHaveAttribute('href', '/tenants/tenant-a/settings/recovery-key')
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled()
  })
})

describe('values outside the presets', () => {
  it('names a custom retention and schedule as current, without raw seconds or cron text, and lets a preset replace them', async () => {
    const custom = withConfiguration({}, { retention: { ...job.retention!, keepForSeconds: 45 * 86400 }, plan: withPlan({ cronExpression: '0 8,20 * * *' }) })
    mount([custom])
    expect(screen.queryByText(/0 8,20|3888000/)).not.toBeInTheDocument()
    await change('Zamanlama')
    const types = within(screen.getByRole('group', { name: 'Zamanlama türü' }))
    for (const button of types.getAllByRole('button')) expect(button).toHaveAttribute('aria-pressed', 'false')
    fireEvent.click(types.getByRole('button', { name: 'Her gün' }))
    expect(types.getByRole('button', { name: 'Her gün' })).toHaveAttribute('aria-pressed', 'true')
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Değişiklikleri at' }))
    await change('Saklama ve şifreleme')
    const retention = screen.getByLabelText('Saklama süresi')
    expect(within(retention).getByRole('option', { name: '45 gün (mevcut)' })).toBeInTheDocument()
    expect(retention).toHaveValue('custom')
    expect(screen.queryByText(/3888000|saniye/)).not.toBeInTheDocument()
    fireEvent.change(retention, { target: { value: String(14 * 86400) } })
    expect(retention).toHaveValue(String(14 * 86400))
  })

  it('notes that non-standard hidden settings are kept, without listing them or offering a reset', async () => {
    mount()
    await change('Zamanlama')
    const form = screen.getByRole('form', { name: 'Zamanlama' })
    expect(within(form).getByText('Bu işte standart dışı gelişmiş ayarlar var; korunuyor.')).toBeInTheDocument()
    expect(within(form).queryByRole('button', { name: /Sıfırla|varsayılan/i })).not.toBeInTheDocument()
    expect(within(form).queryByText(/Linear|acme\/erp|7200/)).not.toBeInTheDocument()
  })

  it('shows no such note on a standard job', async () => {
    const standard = withConfiguration({ stagingReference: 'default', storagePrefix: '', sourceSite: null, copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred' }, {
      retryPolicy: { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 600, backoff: 'Exponential', jitter: 0.2 }, overlapPolicy: 'Skip',
      plan: withPlan({ missedRunGraceSeconds: 1800 }), retention: { ...job.retention!, deleteGracePeriodSeconds: 86400 },
    })
    mount([standard])
    await change('Zamanlama')
    expect(screen.queryByText(/standart dışı gelişmiş ayarlar/)).not.toBeInTheDocument()
  })
  it('keeps the full schedule switch disabled while a typed backup is on', async () => {
    const typed = { ...job, plan: { entries: [...job.plan!.entries, { backupType: 'Differential' as const, schedule: { ...full().schedule, enabled: true } }] } }
    mount([typed])
    await change('Zamanlama')
    expect(screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' })).toBeDisabled()
    expect(screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' })).toBeChecked()
  })
})


describe('leaving with unsaved changes', () => {
  it('shows only the setting being edited and returns to the list with focus on its opener', async () => {
    mount()
    await change('Zamanlama')
    expect(screen.queryByRole('button', { name: 'Değiştir: Hedef' })).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'Zamanlama' })).toHaveFocus()
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Değiştir: Zamanlama' })).toHaveFocus())
    expect(screen.getByRole('button', { name: 'Değiştir: Hedef' })).toBeInTheDocument()
  })

  it('asks before another tab opens, and keeps editing when told to stay', async () => {
    mount()
    await change('Zamanlama')
    fireEvent.change(screen.getByLabelText('Saat'), { target: { value: '08:00' } })
    fireEvent.click(screen.getByRole('tab', { name: 'Günlükler' }))
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Değişiklikler kaydedilmedi' })).getByRole('button', { name: 'Vazgeç' }))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
    expect(screen.getByRole('form', { name: 'Zamanlama' })).toBeInTheDocument()
  })

  it('asks before the page is left for the list', async () => {
    const router = mount()
    await change('Kaynak')
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'Yeni ad' } })
    await userEvent.click(within(screen.getByRole('navigation', { name: 'Sayfa yolu' })).getByRole('link', { name: 'Yedekleme işleri' }))
    const dialog = within(await screen.findByRole('alertdialog', { name: 'Değişiklikler kaydedilmedi' }))
    expect(router.state.location.pathname).toBe('/tenants/tenant-a/backup-jobs/job-a')
    fireEvent.click(dialog.getByRole('button', { name: 'Değişiklikleri at' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/tenants/tenant-a/backup-jobs'))
  })
})
