import { describe, expect, it } from 'vitest'
import { canCreateJob, databaseAvailability, databaseSelectable, instanceEndpoint, instanceUnusableReason, isScanActive, plainReasonText, supportsDiscovery } from './status'
import { makeDatabase, makeInstance } from './test-fixtures'

describe('canCreateJob', () => {
  it('needs a present, authenticated instance with host and port', () => {
    expect(canCreateJob(makeInstance())).toBe(true)
    expect(canCreateJob(makeInstance({ presence: 'Missing' }))).toBe(false)
    expect(canCreateJob(makeInstance({ access: 'CredentialsRequired' }))).toBe(false)
    expect(canCreateJob(makeInstance({ access: 'AuthenticationFailed' }))).toBe(false)
    expect(canCreateJob(makeInstance({ port: null }))).toBe(false)
    expect(canCreateJob(makeInstance({ host: '' }))).toBe(false)
  })
  it('accepts a named SQL Server instance without a port, but no other engine without one', () => {
    expect(canCreateJob(makeInstance({ port: null, instanceName: 'MSSQLSERVER25' }))).toBe(true)
    expect(canCreateJob(makeInstance({ engine: 'postgres', port: null, instanceName: 'MSSQLSERVER25' }))).toBe(false)
    expect(canCreateJob(makeInstance({ port: null, instanceName: null }))).toBe(false)
  })
  it('rejects a named SQL Server instance that is not authenticated', () => {
    expect(canCreateJob(makeInstance({ port: null, instanceName: 'MSSQLSERVER25', access: 'CredentialsRequired' }))).toBe(false)
  })
})
describe('databaseSelectable', () => {
  const instance = makeInstance()
  it('accepts an online user database that is not covered', () => expect(databaseSelectable(makeDatabase(), instance)).toBe(true))
  it.each([
    ['system', { isSystem: true }],
    ['offline', { state: 'Offline' as const }],
    ['unsupported full backup', { fullBackup: 'Unsupported' as const }],
    ['covered by a job', { jobs: [{ id: 'j', name: 'n', enabled: true }] }],
    ['missing', { presence: 'Missing' as const }],
  ])('rejects a %s database', (_name, patch) => {
    const database = makeDatabase(patch)
    expect(databaseSelectable(database, instance)).toBe(false)
    expect(databaseAvailability(database, instance).reason).toBeTruthy()
  })
  it('accepts Unknown full-backup support but never on an unusable instance', () => {
    expect(databaseSelectable(makeDatabase({ fullBackup: 'Unknown' }), instance)).toBe(true)
    expect(databaseSelectable(makeDatabase(), makeInstance({ access: 'CredentialsRequired' }))).toBe(false)
  })
})
describe('scan polling predicate', () => {
  it('polls only while a scan is requested or running', () => {
    expect(isScanActive(undefined)).toBe(false)
    expect(isScanActive([{ scanState: 'Idle' }])).toBe(false)
    expect(isScanActive([{ scanState: 'Idle' }, { scanState: 'Requested' }])).toBe(true)
    expect(isScanActive([{ scanState: 'Running' }])).toBe(true)
  })
})
describe('supportsDiscovery', () => {
  it('reads the discovery capability', () => {
    expect(supportsDiscovery([{ identifier: 'discovery.database-inventory', support: 'Supported', version: null, metadata: null }])).toBe(true)
    expect(supportsDiscovery([{ identifier: 'discovery.database-inventory', support: 'Unsupported', version: null, metadata: null }])).toBe(false)
    expect(supportsDiscovery([])).toBe(false)
  })
})
describe('instance endpoint and unusable reason', () => {
  it('shows a named instance as host\\instance and a ported instance as host:port', () => {
    expect(instanceEndpoint(makeInstance({ port: null, instanceName: 'MSSQLSERVER25' }))).toBe('localhost\\MSSQLSERVER25')
    expect(instanceEndpoint(makeInstance())).toBe('localhost:1433')
    expect(instanceEndpoint(makeInstance({ port: null }))).toBe('localhost')
  })
  it('gives a plain reason for an unusable instance and none for a usable one', () => {
    expect(instanceUnusableReason(makeInstance({ access: 'CredentialsRequired', accessReasonCode: 'credentials_required' }))).toMatch(/Kimlik bilgisi gerekli/)
    expect(instanceUnusableReason(makeInstance({ access: 'AuthenticationFailed', accessReasonCode: 'authentication_failed' }))).toMatch(/Kimlik doğrulaması başarısız/)
    expect(instanceUnusableReason(makeInstance({ port: null }))).toMatch(/Bağlanılacak adres bulunamadı/)
    expect(instanceUnusableReason(makeInstance({ access: 'CredentialsRequired', accessReasonCode: 'weird_new_code' }))).not.toContain('weird_new_code')
    expect(instanceUnusableReason(makeInstance())).toBeNull()
  })
})
describe('databaseAvailability', () => {
  const instance = makeInstance()
  it('calls an online user database that no job covers backupable, without a reason', () => {
    expect(databaseAvailability(makeDatabase(), instance)).toEqual({ kind: 'available', reason: null })
  })
  it('tells an already covered database apart from an unbackupable one', () => {
    const covered = databaseAvailability(makeDatabase({ jobs: [{ id: 'j', name: 'n', enabled: true }] }), instance)
    expect(covered.kind).toBe('covered')
    expect(covered.reason).toBeTruthy()
  })
  it.each([
    ['a system database', { isSystem: true }],
    ['an offline database', { state: 'Offline' as const }],
    ['a database without full backup support', { fullBackup: 'Unsupported' as const, fullBackupReasonCode: 'connections-disallowed' }],
    ['a database no longer seen', { presence: 'Missing' as const }],
  ])('gives %s a plain reason', (_name, patch) => {
    const result = databaseAvailability(makeDatabase(patch), instance)
    expect(result.kind).toBe('unavailable')
    expect(result.reason).toBeTruthy()
  })
  it('never shows a raw reason code as the reason', () => {
    const result = databaseAvailability(makeDatabase({ fullBackup: 'Unsupported', fullBackupReasonCode: 'weird_new_code' }), instance)
    expect(result.kind).toBe('unavailable')
    expect(result.reason).not.toContain('weird_new_code')
  })
  it('is unavailable for every database of an unusable instance, without repeating the server reason per row', () => {
    expect(databaseAvailability(makeDatabase(), makeInstance({ access: 'CredentialsRequired' }))).toEqual({ kind: 'unavailable', reason: null })
  })
})
describe('discovery reason wording', () => {
  it('tells an untrusted server certificate from a failed login on a server that answered', () => {
    expect(plainReasonText('server_certificate_untrusted')).toMatch(/sertifikası doğrulanamadı/)
    expect(plainReasonText('server_certificate_untrusted')).not.toBe(plainReasonText('connection_failed'))
  })
})
