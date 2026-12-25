import { describe, expect, it } from 'vitest'
import { initialValues, switchEngine } from './job-form-values'
import type { BackupJob } from './types'

describe('file source start', () => {
  it('starts a new file source with nothing selected', () => {
    const values = initialValues()
    const { configuration } = switchEngine(values.configuration, {}, 'file-system')
    expect(configuration.files?.paths).toEqual([])
  })

  it('keeps a saved complete source as the dot path when editing', () => {
    const values = initialValues()
    const job = {
      name: 'n', agentId: 'a',
      configuration: { ...values.configuration, engine: 'file-system', database: 'documents', files: { paths: ['.'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' } },
      retryPolicy: values.retry, overlapPolicy: 'Skip', retention: values.retention,
      plan: { entries: [{ backupType: 'Full', schedule: values.plan[0]!.schedule }] },
    } as unknown as BackupJob
    expect(initialValues(job).configuration.files?.paths).toEqual(['.'])
  })
})
