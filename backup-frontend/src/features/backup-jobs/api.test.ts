import { beforeEach, describe, expect, it, vi } from 'vitest'
import { apiRequest } from '@/lib/api/client'
import { changeBackupPlan, changeBackupRetention, getHealthTimeline, saveBackupJob } from './api'
import type { BackupJobInput } from './types'

vi.mock('@/lib/api/client', async importOriginal => ({ ...(await importOriginal()), apiRequest: vi.fn().mockResolvedValue({ id: 'job-a' }) }))

function sentJson(): Record<string, unknown> {
  const json = vi.mocked(apiRequest).mock.calls[0]![1]?.json
  if (!json || typeof json !== 'object') throw new Error('json body missing')
  return Object.fromEntries(Object.entries(json))
}
const input: BackupJobInput = {
  name: 'Nightly', agentId: 'agent-a', overlapPolicy: 'Skip', enabled: true,
  configuration: { engine: 'mssql', database: 'ERP', host: 'sql', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false, stagingReference: 'default', storagePrefix: '', destinations: [{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }], requiredVerifiedReplicaCount: 1, copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off' },
  retryPolicy: { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 300, backoff: 'Exponential', jitter: 0.2 },
  plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: '0 2 * * *', timeZone: 'Europe/Istanbul', missedRunGraceSeconds: 3600 } }] },
  retention: { enabled: true, keepForSeconds: 100, deleteGracePeriodSeconds: 10 },
}
const plan = { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: '0 2 * * *', timeZone: 'Europe/Istanbul', missedRunGraceSeconds: 3600 } }] }
beforeEach(() => vi.mocked(apiRequest).mockClear())

describe('saveBackupJob', () => {
  it('düzenlemede tek PUT ile zamanlama, saklama ve enabled gönderir', async () => {
    await saveBackupJob('tenant-a', input, 'job-a')
    expect(apiRequest).toHaveBeenCalledTimes(1)
    const [path, options] = vi.mocked(apiRequest).mock.calls[0]!
    expect(path).toContain('backup-jobs/job-a')
    expect(options).toMatchObject({ method: 'PUT', json: { ...input, plan } })
  })
  it('plan gönderilmediğinde mevcut planı korur', async () => {
    await saveBackupJob('tenant-a', { ...input, plan: null }, 'job-a')
    expect(apiRequest).toHaveBeenCalledTimes(1)
    expect(sentJson()).not.toHaveProperty('plan')
  })
  it('pasif iş oluşturma tek POST ve enabled:false gönderir', async () => {
    await saveBackupJob('tenant-a', { ...input, enabled: false })
    expect(apiRequest).toHaveBeenCalledTimes(1)
    const [path, options] = vi.mocked(apiRequest).mock.calls[0]!
    expect(path).toMatch(/backup-jobs$/)
    expect(options).toMatchObject({ method: 'POST', json: { enabled: false, plan, retention: input.retention } })
  })
})

it('sends the job version on PUTs', async () => {
  await saveBackupJob('tenant-a', input, 'job-a', undefined, '42')
  expect(sentJson()).toMatchObject({ version: '42' })
  vi.mocked(apiRequest).mockClear()
  await changeBackupPlan('tenant-a', 'job-a', plan as never, '42')
  expect(sentJson()).toMatchObject({ version: '42' })
  vi.mocked(apiRequest).mockClear()
  await changeBackupRetention('tenant-a', 'job-a', input.retention!, '42')
  expect(sentJson()).toMatchObject({ version: '42' })
})

it('asks the day summary for the browser\'s IANA time zone', async () => {
  vi.mocked(apiRequest).mockClear()
  await getHealthTimeline('tenant-a')
  expect(vi.mocked(apiRequest).mock.calls[0]![0]!).toBe(`tenants/tenant-a/backup-jobs/health-timeline?timeZone=${encodeURIComponent(Intl.DateTimeFormat().resolvedOptions().timeZone)}`)
})
