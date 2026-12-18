import { describe, expect, it } from 'vitest'
import { draftValues, initialValues } from './job-form-values'

describe('wizard draft', () => {
  it('never carries a typed database password', () => {
    const values = initialValues()
    values.configuration = { ...values.configuration, databaseLogin: { userName: 'sa', password: 'very-secret' } }
    const draft = draftValues(values)
    expect(JSON.stringify(draft)).not.toContain('very-secret')
    expect(draft.configuration.databaseLogin).toBeNull()
    expect(draft.name).toBe(values.name)
    expect(draft.configuration.host).toBe(values.configuration.host)
  })
})
