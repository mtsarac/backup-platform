import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, Route, RouterProvider } from 'react-router-dom'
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
async function scheduleStep() {
  await screen.findByRole('button', { name: 'İleri' })
  next(3)
  await screen.findByRole('group', { name: 'Yedek türleri' })
}
const tab = (name: string) => screen.getByRole('tab', { name })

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

  it('offers both types off by default with one plain sentence each, and no copy-only control', async () => {
    mount()
    await scheduleStep()
    const types = screen.getByRole('group', { name: 'Yedek türleri' })
    expect(screen.getByText('Tam yedek zaten alınıyor. Arada kaybı azaltmak ister misiniz?')).toBeInTheDocument()
    expect(within(types).getByRole('switch', { name: 'Fark yedeklemesi' })).not.toBeChecked()
    expect(within(types).getByRole('switch', { name: 'İşlem günlüğü yedeklemesi' })).not.toBeChecked()
    expect(within(types).getByText(/Fark yedeği tam yedekten küçüktür/)).toBeInTheDocument()
    expect(within(types).getByText(/İşlem günlüğü yedeği.*15 dakika/)).toBeInTheDocument()
    expect(screen.queryByText('Kurtarma modeli')).not.toBeInTheDocument()
  })

  it('requires turning copy-only off with an explanation and anchor confirmation before enabling a type', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeklemesi' }))
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('Copy-only kapatılsın mı?')
    expect(screen.getByRole('alertdialog')).toHaveTextContent('bir sonraki tam yedek')
    fireEvent.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(screen.getByRole('switch', { name: 'Fark yedeklemesi' })).not.toBeChecked()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeklemesi' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Copy-only kapat ve devam et' }))
    expect(screen.getByRole('switch', { name: 'Fark yedeklemesi' })).toBeChecked()
    expect(screen.getByText(/Copy-only kapalı/)).toBeInTheDocument()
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

  it('prefills editable six hours and fifteen minutes with zone, grace and next-run preview', async () => {
    mount()
    await scheduleStep()
    fireEvent.click(screen.getByRole('switch', { name: 'Fark yedeklemesi' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Copy-only kapat ve devam et' }))
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeklemesi' }))
    fireEvent.click(tab('Zamanlamalar'))
    const differential = screen.getByRole('button', { name: 'Değiştir: Fark yedeklemesi' })
    fireEvent.click(differential)
    expect(screen.getByLabelText('Saat dilimi')).toHaveValue(Intl.DateTimeFormat().resolvedOptions().timeZone)
    expect(screen.getByLabelText('Tolerans (dakika)')).toHaveValue(30)
    expect(screen.getByText(/Sonraki çalışma: .* \(.+\)/)).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Her 6 saat' }).length).toBeGreaterThan(0)
    fireEvent.change(screen.getByLabelText('Tolerans (dakika)'), { target: { value: '12' } })
    fireEvent.change(screen.getByLabelText('Saat dilimi'), { target: { value: 'Europe/Istanbul' } })
    fireEvent.click(screen.getByRole('button', { name: 'Kapat: Fark yedeklemesi' }))
    fireEvent.click(screen.getByRole('button', { name: 'Değiştir: İşlem günlüğü yedeklemesi' }))
    expect(screen.getByLabelText('Saat dilimi')).toHaveValue(Intl.DateTimeFormat().resolvedOptions().timeZone)
    expect(screen.getByLabelText('Tolerans (dakika)')).toHaveValue(15)
    fireEvent.click(screen.getByRole('button', { name: 'Kapat: İşlem günlüğü yedeklemesi' }))
    fireEvent.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    const entries = vi.mocked(saveBackupJob).mock.calls[0]![1]!.plan!.entries
    expect(entries.find(entry => entry.backupType === 'Differential')!.schedule).toMatchObject({ cronExpression: '0 */6 * * *', timeZone: 'Europe/Istanbul', missedRunGraceSeconds: 720 })
    expect(entries.find(entry => entry.backupType === 'TransactionLog')!.schedule).toMatchObject({ cronExpression: '*/15 * * * *', missedRunGraceSeconds: 900 })
  })

  it('shows the recovery model notice when log is on and a warning when discovery says SIMPLE, without changing anything', async () => {
    const detail = makeDetail()
    vi.mocked(getDiscoveryInstance).mockResolvedValue({ ...detail, databases: detail.databases.map(database => database.name === 'ERP' ? { ...database, recoveryModel: 'Simple' } : database) })
    mount()
    await scheduleStep()
    expect(screen.queryByText('Kurtarma modeli')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeklemesi' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Copy-only kapat ve devam et' }))
    expect(screen.getByText('Kurtarma modeli')).toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent('SIMPLE')
    expect(screen.getByRole('alert')).toHaveTextContent('platform değiştirmez')
    expect(screen.queryByText(/Modeli FULL yap/)).not.toBeInTheDocument()
  })

  it('shows only the neutral notice when discovery has no answer or says Unknown', async () => {
    for (const recoveryModel of [null, 'Unknown']) {
      vi.clearAllMocks()
      const detail = makeDetail()
      vi.mocked(getAgents).mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL Agent', operationalStatus: 'Online', connectivity: 'online', capabilities: [{ identifier: 'discovery.database-inventory', support: 'Supported' }] }] as never)
      vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota())
      vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] })
      vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog })
      vi.mocked(getDiscoveryAgents).mockResolvedValue({ items: [makeStatus()] })
      vi.mocked(getDiscoveryInstances).mockResolvedValue({ items: [makeInstance()] })
      vi.mocked(getDiscoveryInstance).mockResolvedValue({ ...detail, databases: detail.databases.map(database => database.name === 'ERP' ? { ...database, recoveryModel } : database) })
      vi.mocked(rescanDiscoveryAgent).mockResolvedValue(makeStatus())
      vi.mocked(saveBackupJob).mockResolvedValue({} as never)
      mount()
      await scheduleStep()
      fireEvent.click(screen.getByRole('switch', { name: 'İşlem günlüğü yedeklemesi' }))
      fireEvent.click(await screen.findByRole('button', { name: 'Copy-only kapat ve devam et' }))
      expect(screen.getByText('Kurtarma modeli')).toBeInTheDocument()
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    }
  })

  it('shows nothing of the backup types question for PostgreSQL or file sources', async () => {
    mount('/tenants/tenant-a/backup-jobs/new')
    fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
    fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
    fireEvent.click(screen.getByRole('radio', { name: 'PostgreSQL' }))
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
    fireEvent.change(screen.getByLabelText('PostgreSQL ana bilgisayarı'), { target: { value: 'pg' } })
    fireEvent.change(screen.getByLabelText('Veritabanı'), { target: { value: 'crm' } })
    fireEvent.change(screen.getByLabelText('Veritabanı kullanıcı adı'), { target: { value: 'u' } })
    fireEvent.change(screen.getByLabelText('Veritabanı parolası'), { target: { value: 'p' } })
    next(3)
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
