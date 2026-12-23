import { afterEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { failureMessage } from './failure-messages'

const causes: [string, 'restore' | undefined][] = [
  ...['ChainAnchorMissing', 'system_database_master', 'system_database_tempdb', 'system_database_model', 'database_snapshot', 'chain_copy_only', 'chain_job_exists', 'chain_required', 'chain_anchor_missing', 'recovery_model_simple', 'recovery_model_unknown', 'agent_backup_type_unsupported', 'backup_type_not_in_plan', 'copy_only_confirmation_required'].map(code => [code, undefined] as [string, undefined]),
  ...['ProtocolVersionUnsupported', 'UnsupportedLayout', 'ServerTlsUnavailable'].map(code => [code, 'restore'] as [string, 'restore']),
]

describe('failure cause catalog', () => {
  afterEach(() => changeLanguage('tr'))

  it.each(causes)('names %s in Turkish and English', async (code, scope) => {
    const unknown = failureMessage('not-a-code', scope)
    expect(failureMessage(code, scope)).not.toBe(unknown)

    await changeLanguage('en')

    expect(failureMessage(code, scope)).not.toMatch(/[çğışöüİ]/i)
    expect(failureMessage(code, scope)).not.toBe(failureMessage('not-a-code', scope))
  })
})
