import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, MemoryRouter, Route, RouterProvider } from 'react-router-dom'
import { BackupTypesQuestion } from '@/features/backup-jobs/steps/schedule-step'
import { useJobForm } from '@/features/backup-jobs/use-job-form'
import type { BackupJob } from '@/features/backup-jobs/types'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { saveBackupJob } from '@/features/backup-jobs/api'
import { getAgents } from '@/features/agents/api'
import { getDiscoveryAgents, getDiscoveryInstance, getDiscoveryInstances, rescanDiscoveryAgent, saveDiscoveryCredential, verifyDiscoveryInstance } from '@/features/discovery/api'
import { makeDetail, makeInstance, makeStatus } from '@/features/discovery/test-fixtures'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'
import { validateStep } from '@/features/backup-jobs/job-wizard-model'
import { initialValues, typedDefaults } from '@/features/backup-jobs/job-form-values'
import { BackupJobWizardPage } from './backup-job-wizard-page'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/agents/api', () => ({ getAgents: vi.fn() }))
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/discovery/api')
vi.mock('@/features/backup-jobs/api', () => ({ saveBackupJob: vi.fn(), getBackupJob: vi.fn(), getBackupJobHealth: vi.fn(), getBackupJobs: vi.fn(), getOccurrences: vi.fn(), startJobRun: vi.fn(), setJobEnabled: vi.fn() }))

const beforeFixture = {
  name: 'ERP',
  agentId: 'agent-a',
  enabled: true,
  overlapPolicy: 'Skip',
  plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: '0 2 * * *', timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, missedRunGraceSeconds: 1800 } }] },
  retryPolicy: { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 600, backoff: 'Exponential', jitter: 0.2 },
  retention: { enabled: true, keepForSeconds: 2592000, deleteGracePeriodSeconds: 86400 },
  configuration: {
    engine: 'mssql', database: 'ERP', host: 'localhost', port: 1433, integratedSecurity: false, databaseCredentialReference: 'sql-main',
    encrypt: true, trustServerCertificate: true, stagingReference: 'default', storagePrefix: '', requiredVerifiedReplicaCount: 1,
    copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Required',
    destinations: [{ storageProvider: 'central', storageConnectionId: 'conn-central', storageExecutionLocation: 'Backend', isPrimary: true }],
  },
}

function mount(route = '/tenants/tenant-a/backup-jobs/new?discoveryInstance=inst-1&database=ERP') {
  const router = createMemoryRouter(createRoutesFromElements(<>
    <Route path="/tenants/:tenantId/backup-jobs/new" element={<BackupJobWizardPage />} />
    <Route path="/tenants/:tenantId/backup-jobs" element={<p>Job listesi</p>} />
  </>), { initialEntries: [route] })
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}><RouterProvider router={router} /></QueryClientProvider>)
}
const next = (times = 1) => { for (let i = 0; i < times; i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' })) }
const back = (times = 1) => { for (let i = 0; i < times; i++) fireEvent.click(screen.getByRole('button', { name: 'Geri' })) }
const finishParts = () => { for (let i = 0; i < 4 && !screen.queryByRole('button', { name: 'Kaydet' }); i++) next() }
const tab = (name: string) => screen.getByRole('tab', { name })

async function scheduleStep() {
  await screen.findByLabelText('İş adı')
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
  fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'ERP' } })
  next(2)
  await screen.findByRole('group', { name: 'Yedek türleri' })
}
const confirmCopyOnly = async () => {
  fireEvent.click(await screen.findByRole('button', { name: 'Bağımsız kopyayı kapat ve devam et' }))
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getAgents).mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL Agent', operationalStatus: 'Online', connectivity: 'online', capabilities: [{ identifier: 'discovery.database-inventory', support: 'Supported' }] }] as never)
  vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] })
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
  vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
  vi.mocked(getDiscoveryInstances).mockResolvedValue({ items: [makeInstance()] })
  vi.mocked(getDiscoveryInstance).mockResolvedValue(makeDetail({ databases: [
    makeDetail().databases[0]!, makeDetail().databases[1]!, makeDetail().databases[2]!, makeDetail().databases[3]!,
  ] }))
  vi.mocked(rescanDiscoveryAgent).mockResolvedValue(makeStatus())
  vi.mocked(saveDiscoveryCredential).mockResolvedValue(makeInstance())
  vi.mocked(verifyDiscoveryInstance).mockResolvedValue(makeStatus())
  vi.mocked(saveBackupJob).mockResolvedValue({} as never)
})

describe('wizard backup types and schedules', () => {
  it('sends exactly today\'s request body when the customer changes nothing', async () => {
    mount()
    await scheduleStep()
    finishParts()
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]).toEqual(beforeFixture)
  })

  it('has no axe violations on the backup types, schedules and protection tabs', async () => {
    mount()
    await scheduleStep()
    expect(await axeViolations(document.body)).toEqual([])
    fireEvent.click(tab('Zamanlamalar'))
    expect(await axeViolations(document.body)).toEqual([])
    fireEvent.click(tab('Saklama ve koruma'))
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('walks through types, schedules and protection with İleri and Geri before changing step', async () => {
    mount()
    await scheduleStep()
    expect(tab('Yedek türleri')).toHaveAttribute('aria-selected', 'true')
    next()
    expect(tab('Zamanlamalar')).toHaveAttribute('aria-selected', 'true')
    next()
    expect(tab('Saklama ve koruma')).toHaveAttribute('aria-selected', 'true')
    next()
    expect(screen.getByRole('button', { name: 'Kaydet' })).toBeInTheDocument()
    back()
    expect(tab('Saklama ve koruma')).toHaveAttribute('aria-selected', 'true')
    back()
    expect(tab('Zamanlamalar')).toHaveAttribute('aria-selected', 'true')
    back()
    expect(tab('Yedek türleri')).toHaveAttribute('aria-selected', 'true')
    back()
    expect(screen.getByRole('combobox', { name: 'Depolama bağlantısı' })).toBeInTheDocument()
  })

  it('offers both types off by default with one plain sentence each, and no copy-only control', async () => {
    mount()
    await scheduleStep()
    const types = screen.getByRole('group', { name: 'Yedek türleri' })
    expect(screen.getByText('Tam yedek her zaman alınır. İki tam yedek arasında daha az veri kaybetmek için başka yedek türleri de ekleyebilirsiniz.')).toBeInTheDocument()
    expect(within(types).getByRole('switch', { name: 'Fark yedeği' })).not.toBeChecked()
    expect(within(types).getByRole('switch', { name: 'İşlem günlüğü yedeği' })).not.toBeChecked()
    expect(within(types).getByText(/Son tam yedekten sonra değişen verileri alır/)).toBeInTheDocument()
    expect(within(types).getByText(/Seçtiğiniz ana geri dönebilirsiniz.*15 dakikalık/)).toBeInTheDocument()
    expect(screen.queryByText('Kurtarma modeli')).not.toBeInTheDocument()
    expect(screen.queryByText(/Bağımsız kopya kapalı/)).not.toBeInTheDocument()
  })

  it('requires turning copy-only off with an explanation and anchor confirmation before enabling a type', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeği' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Sıradaki tam yedek, sonraki fark ve işlem günlüğü yedeklerinin temeli olur.')
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(screen.getByRole('switch', { name: 'Fark yedeği' })).not.toBeChecked()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeği' }))
    await confirmCopyOnly()
    expect(screen.getByRole('switch', { name: 'Fark yedeği' })).toBeChecked()
    expect(screen.getByText(/Bağımsız kopya kapalı/)).toBeInTheDocument()
    finishParts()
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    expect(vi.mocked(saveBackupJob).mock.calls[0]![1]).toMatchObject({
      configuration: { copyOnly: false },
      plan: {
        confirmNextFullIsAnchor: true,
        entries: [
          { backupType: 'Full', schedule: beforeFixture.plan.entries[0]!.schedule },
          { backupType: 'Differential', schedule: { enabled: true, cronExpression: typedDefaults.Differential.cronExpression, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, missedRunGraceSeconds: 1800 } },
        ],
      },
    })
  })

  it('keeps the full schedule enabled when a typed backup is turned on', async () => {
    const base = initialValues()
    mount(undefined, {
      values: { ...base, name: 'ERP', agentId: 'agent-a', configuration: { ...base.configuration, copyOnly: false, database: 'ERP', host: 'localhost' },
        plan: [{ ...base.plan[0]!, schedule: { ...base.plan[0]!.schedule, enabled: false } }] },
      discovered: null, step: 'schedule-protection',
    })
    await screen.findByRole('switch', { name: 'Fark yedeği' })
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeği' }))
    fireEvent.click(tab('Zamanlamalar'))
    expect(screen.getByRole('switch', { name: 'Tam yedek zamanlaması etkin' })).toBeChecked()
    expect(validateStep('schedule', { ...base, configuration: { ...base.configuration, copyOnly: false },
      plan: [{ ...base.plan[0]!, schedule: { ...base.plan[0]!.schedule, enabled: false } },
        { backupType: 'Differential', schedule: { ...base.plan[0]!.schedule, enabled: true }, draft: null }] }).plan).toBe('Tam yedek zamanlaması zincir için zorunlu.')
  })
  it('renders the plan validation error in the DOM for a legacy chain draft with Full disabled', async () => {
    const base = initialValues()
    mount(undefined, {
      values: {
        ...base, name: 'ERP', agentId: 'agent-a', configuration: { ...base.configuration, engine: 'mssql', database: 'ERP', host: 'localhost', copyOnly: false },
        plan: [{ ...base.plan[0]!, schedule: { ...base.plan[0]!.schedule, enabled: false } },
          { backupType: 'Differential', schedule: { ...base.plan[0]!.schedule, enabled: true }, draft: null }],
      },
      discovered: null, step: 'schedule-protection',
    })
    await screen.findByRole('button', { name: 'İleri' })
    next(3)
    expect(await screen.findByRole('alert')).toHaveTextContent('Tam yedek zamanlaması zincir için zorunlu.')
    expect(saveBackupJob).not.toHaveBeenCalled()
  })

  it('requires the same confirmation when turning on a saved disabled differential entry in a copy-only plan', async () => {
    const job = { ...beforeFixture, id: 'job-1', plan: { entries: [...beforeFixture.plan.entries, { backupType: 'Differential', schedule: { enabled: false, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800 } }] } } as unknown as BackupJob
    function SavedJobTypes() {
      return <BackupTypesQuestion form={useJobForm({ job })} />
    }
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><SavedJobTypes /></MemoryRouter></QueryClientProvider>)
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeği' }))
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument()
    await confirmCopyOnly()
    expect(screen.getByRole('switch', { name: 'Fark yedeği' })).toBeChecked()
  })

  it('prefills editable six hours and fifteen minutes with zone, grace and next-run preview', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeği' }))
    await confirmCopyOnly()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeği' }))
    next()
    expect(screen.getByText('Her 6 saat')).toBeInTheDocument()
    expect(screen.getByText('Her 15 dakika')).toBeInTheDocument()
    expect(screen.getAllByText(/Sonraki: /).length).toBeGreaterThan(0)
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir - Fark yedeği' }))
    expect(screen.queryByRole('button', { name: 'Dakika aralığıyla' })).not.toBeInTheDocument()
    expect(screen.getByLabelText('Saat dilimi')).toHaveValue(Intl.DateTimeFormat().resolvedOptions().timeZone)
    expect(screen.getByLabelText('Gecikme payı (dakika)')).toHaveValue(30)
    expect(screen.getByText('Bilgisayar o saatte kapalıysa ve bu süre içinde açılırsa yedek yine alınır.')).toBeInTheDocument()
    expect(screen.getByText(/Sonraki çalışma: .*/)).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Her 6 saat' }).length).toBeGreaterThan(0)
    fireEvent.change(screen.getByLabelText('Gecikme payı (dakika)'), { target: { value: '12' } })
    fireEvent.change(screen.getByLabelText('Saat dilimi'), { target: { value: 'Europe/Istanbul' } })
    fireEvent.click(screen.getByRole('button', { name: 'Tamam - Fark yedeği' }))
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir - İşlem günlüğü yedeği' }))
    expect(screen.getByLabelText('Saat dilimi')).toHaveValue(Intl.DateTimeFormat().resolvedOptions().timeZone)
    expect(screen.getByLabelText('Gecikme payı (dakika)')).toHaveValue(15)
    expect(screen.getByRole('button', { name: 'Dakika aralığıyla' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Tamam - İşlem günlüğü yedeği' }))
    finishParts()
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    const entries = vi.mocked(saveBackupJob).mock.calls[0]![1]!.plan!.entries
    expect(entries.find(entry => entry.backupType === 'Differential')!.schedule).toMatchObject({ cronExpression: '0 */6 * * *', timeZone: 'Europe/Istanbul', missedRunGraceSeconds: 720 })
    expect(entries.find(entry => entry.backupType === 'TransactionLog')!.schedule).toMatchObject({ cronExpression: '*/15 * * * *', missedRunGraceSeconds: 900 })
  })

  it('shows the real log interval in the plain sentence when it changes', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeği' }))
    await confirmCopyOnly()
    expect(screen.getByText(/varsayılan ayarda en fazla 15 dakikalık/)).toBeInTheDocument()
    next()
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir - İşlem günlüğü yedeği' }))
    fireEvent.click(screen.getByRole('button', { name: 'Her 30 dakika' }))
    fireEvent.click(screen.getByRole('button', { name: 'Tamam - İşlem günlüğü yedeği' }))
    back()
    expect(screen.getByText(/en fazla 30 dakikalık veri kaybolur/)).toBeInTheDocument()
  })

  it('names a day or leaves out a number when log runs daily or on chosen days', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeği' }))
    await confirmCopyOnly()
    next()
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir - İşlem günlüğü yedeği' }))
    fireEvent.click(screen.getByRole('button', { name: 'Her gün' }))
    fireEvent.click(screen.getByRole('button', { name: 'Tamam - İşlem günlüğü yedeği' }))
    back()
    expect(screen.getByText(/en fazla bir günlük veri kaybolur/)).toBeInTheDocument()
    next()
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir - İşlem günlüğü yedeği' }))
    fireEvent.click(screen.getByRole('button', { name: 'Seçili günler' }))
    fireEvent.click(screen.getByRole('button', { name: 'Tamam - İşlem günlüğü yedeği' }))
    back()
    expect(screen.getByText(/en fazla iki işlem günlüğü yedeği arasındaki veri kaybolur/)).toBeInTheDocument()
  })

  it('rejects a zero grace period in the form', async () => {
    mount()
    await scheduleStep()
    next()
    fireEvent.change(screen.getByLabelText('Gecikme payı (dakika)'), { target: { value: '0' } })
    next(2)
    expect(screen.getByRole('alert')).toHaveTextContent('Gecikme payı 1 dakika ile 7 gün arasında olmalı.')
  })

  it('shows the recovery model warning naming the SIMPLE databases, without changing anything', async () => {
    const detail = makeDetail()
    vi.mocked(getDiscoveryInstance).mockResolvedValue({ ...detail, databases: detail.databases.map(database => database.name === 'ERP' || database.name === 'CRM' ? { ...database, recoveryModel: 'Simple' } : database) })
    mount('/tenants/tenant-a/backup-jobs/new?discoveryInstance=inst-1&database=ERP&database=CRM')
    await scheduleStep()
    expect(screen.queryByText('Kurtarma modeli')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeği' }))
    await confirmCopyOnly()
    expect(screen.getByRole('alert')).toHaveTextContent('Bu veritabanlarında işlem günlüğü yedeği alınamaz:')
    expect(screen.getByRole('alert')).toHaveTextContent('ERP, CRM')
    expect(screen.getByRole('alert')).toHaveTextContent('Veritabanı yöneticisi kurtarma modelini FULL yapmalıdır')
    expect(screen.getByRole('alert')).toHaveTextContent('işlem günlüğü yedekleri sonraki tam yedekten sonra başlar')
    expect(screen.getByRole('alert')).toHaveTextContent(/Platform bu ayarı değiştirmez/i)
    expect(screen.queryByText('Kurtarma modeli')).not.toBeInTheDocument()
  })

  it.each([null, 'Unknown'])('shows only the neutral notice when discovery reports %s', async recoveryModel => {
    const detail = makeDetail()
    vi.mocked(getDiscoveryInstance).mockResolvedValue({ ...detail, databases: detail.databases.map(database => database.name === 'ERP' ? { ...database, recoveryModel } : database) })
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeği' }))
    await confirmCopyOnly()
    expect(screen.getByText('Kurtarma modeli')).toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('shows nothing of the backup types question for PostgreSQL or file sources', async () => {
    mount('/tenants/tenant-a/backup-jobs/new')
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
    fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: 'PG' } })
    fireEvent.change(screen.getByLabelText('PostgreSQL ana bilgisayarı'), { target: { value: 'pg' } })
    fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'crm' } })
    fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'u' } })
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'p' } })
    next(2)
    expect(await screen.findByRole('group', { name: 'Zamanlama türü' })).toBeInTheDocument()
    expect(screen.queryByRole('group', { name: 'Yedek türleri' })).not.toBeInTheDocument()
    expect(screen.queryByRole('tab', { name: 'Yedek türleri' })).not.toBeInTheDocument()
  })
})

describe('plan validation', () => {
  const base = initialValues()
  it('blocks a plan with no full entry and a copy-only chain plan', () => {
    expect(validateStep('schedule', base)).toEqual({})
    expect(validateStep('schedule', { ...base, plan: base.plan.filter(entry => entry.backupType !== 'Full') })).toMatchObject({ plan: expect.any(String) })
    expect(validateStep('schedule', { ...base, configuration: { ...base.configuration, copyOnly: true }, plan: [
      base.plan[0]!, { backupType: 'Differential', schedule: { enabled: true, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800 }, draft: null },
    ] })).toMatchObject({ copyOnly: expect.any(String) })
  })
})
