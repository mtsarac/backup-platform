/// <reference types="node" />
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { failureMessage } from './failure-messages'

const declared = (file: string, className: string, scope?: Parameters<typeof failureMessage>[1]) => {
  const source = readFileSync(resolve(import.meta.dirname, '../../../../backup-backend/src/core', file), 'utf8')
  const body = source.split(`static class ${className}`)[1]!.split('\n}')[0]!
  const codes = [...body.matchAll(/const string \w+ = "([^"]+)"/g)].map(match => match[1]!)
  if (codes.length === 0) throw new Error(`No codes found in ${className}`)
  return codes.map(code => [className, code, scope] as const)
}

const causes = [
  ...declared('domain/Backups/BackupFailureCodes.cs', 'BackupFailureCodes'),
  ...declared('domain/Backups/ReplicaRepairFailureCodes.cs', 'ReplicaRepairFailureCodes'),
  ...declared('domain/Backups/BackupScheduleOccurrence.cs', 'BackupAdmissionDenialCodes'),
  ...declared('domain/Restores/RestoreFailureCodes.cs', 'RestoreFailureCodes', 'restore'),
  ...declared('contracts/Restores/RestoreAgentFailureCodes.cs', 'RestoreAgentFailureCodes', 'restore'),
  ...declared('domain/Notifications/NotificationEnums.cs', 'NotificationDeliveryCodes', 'delivery'),
  ...[
    'transport_unavailable', 'secret_unavailable', 'feature_disabled', 'transport_disabled', 'hourly_cap',
    'no_sender', 'insecure_endpoint', 'redirect_not_followed', 'smtp_auth_failed', 'smtp_rejected',
    'smtp_temporary', 'smtp_tls_failed', 'smtp_tls_unavailable', 'smtp_unavailable', 'secret_missing',
    'invalid_endpoint', 'network_denied', 'dns_failed', 'connect_failed', 'timeout', 'send_failed', 'unreachable',
    'http_400', 'http_401', 'http_403', 'http_404', 'http_429', 'http_500', 'http_503',
  ].map(code => ['DeliverySenders', code, 'delivery'] as const),
]

describe('failure cause catalog', () => {
  afterEach(() => changeLanguage('tr'))

  it.each(causes)('%s %s has a Turkish and an English text', async (_, code, scope) => {
    const turkish = failureMessage(code, scope)
    expect(turkish).not.toBe(failureMessage('not-a-code', scope))

    await changeLanguage('en')

    expect(failureMessage(code, scope)).not.toBe(turkish)
    expect(failureMessage(code, scope)).not.toBe(failureMessage('not-a-code', scope))
  })
})
