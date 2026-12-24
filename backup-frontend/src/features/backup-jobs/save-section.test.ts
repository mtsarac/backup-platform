import { beforeEach, describe, expect, it, vi } from 'vitest'
import { changeBackupPlan, changeBackupRetention, getBackupJob, saveBackupJob } from './api'
import { saveJobSection } from './save-section'
import { initialValues } from './job-form-values'
import { savedJob } from './test-fixtures'
import { ApiError } from '@/lib/api/client'

vi.mock('./api', () => ({ getBackupJob: vi.fn(), saveBackupJob: vi.fn(), changeBackupPlan: vi.fn(), changeBackupRetention: vi.fn() }))

const values = initialValues(savedJob)
beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(getBackupJob).mockResolvedValue({ ...savedJob, version: '10' })
  vi.mocked(saveBackupJob).mockImplementation(async (_t, _input, _id, _key, version) => ({ ...savedJob, version: version === '10' ? '11' : '12' }))
  vi.mocked(changeBackupPlan).mockImplementation(async (_t, _id, _plan, version) => ({ ...savedJob, version: version === '10' ? '11' : '12' }))
  vi.mocked(changeBackupRetention).mockImplementation(async (_t, _id, _retention, version) => ({ ...savedJob, version: version === '10' ? '11' : '12' }))
})

describe('saveJobSection', () => {
  it('sends the version from the job answer on every save call', async () => {
    await saveJobSection('tenant-a', 'job-a', { section: 'schedule', base: values, values })
    expect(changeBackupPlan).toHaveBeenCalledWith('tenant-a', 'job-a', expect.anything(), '10')
    await saveJobSection('tenant-a', 'job-a', { section: 'source', base: values, values })
    expect(saveBackupJob).toHaveBeenCalledWith('tenant-a', expect.anything(), 'job-a', undefined, '10')
    await saveJobSection('tenant-a', 'job-a', { section: 'storage', base: values, values })
    expect(saveBackupJob).toHaveBeenCalledTimes(2)
  })

  it('refreshes the version between two saves in the protection section', async () => {
    vi.mocked(getBackupJob).mockResolvedValueOnce({ ...savedJob, version: '10' }).mockResolvedValueOnce({ ...savedJob, version: '11' })
    const next = { ...values, configuration: { ...values.configuration, encryptionPolicy: 'Required' as never }, retention: { ...values.retention, keepForSeconds: 864000 } }
    await saveJobSection('tenant-a', 'job-a', { section: 'protection', base: values, values: next })
    expect(saveBackupJob).toHaveBeenCalledWith('tenant-a', expect.anything(), 'job-a', undefined, '10')
    expect(getBackupJob).toHaveBeenCalledTimes(2)
    expect(changeBackupRetention).toHaveBeenCalledWith('tenant-a', 'job-a', next.retention, '11')
  })

  it('surfaces a 409 setting_changed from the server', async () => {
    vi.mocked(changeBackupPlan).mockRejectedValueOnce(new ApiError(409, { error: 'setting_changed' }))
    await expect(saveJobSection('tenant-a', 'job-a', { section: 'schedule', base: values, values })).rejects.toMatchObject({ status: 409, code: 'setting_changed' })
  })
})
