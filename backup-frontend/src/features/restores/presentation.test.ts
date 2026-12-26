import { describe, expect, it } from 'vitest'
import { databaseStateLabel, precheckLabel, precheckWarningText, restoreInDateRange, restoreWarningText, targetStateDescription } from './presentation'

describe('restore presentation', () => {
  it('says in plain words what a change of the source clock did to a point in time', () => {
    expect(restoreWarningText({ code: 'restored-to-end-of-log', message: 'the data goes up to 2026-03-29 01:00:00 UTC.' })).toContain('2026')
    expect(restoreWarningText({ code: 'clock-changed-near-chosen-time', message: 'so the data can go up to 60 minutes past it.' })).toContain('en fazla 60 dakika')
    expect(restoreWarningText({ code: 'other', message: 'x' })).toBeUndefined()
  })

  it('names a reported database state and keeps unknown ones unknown', () => {
    expect(databaseStateLabel('ONLINE')).toBe('Çevrimiçi')
    expect(databaseStateLabel('online')).toBe('Çevrimiçi')
    expect(databaseStateLabel('RECOVERY_PENDING')).toBe('Kurtarma bekleniyor')
    expect(databaseStateLabel('SOMETHING_ELSE')).toBe('Bilinmiyor')
    expect(databaseStateLabel(null)).toBe('Bilinmiyor')
  })

  it('maps the check ids the PostgreSQL provider and the agent report', () => {
    for (const id of ['postgres.tools', 'postgres.restore', 'postgres.restore-plan', 'postgres.restore-permission', 'postgres.target', 'postgres.archive-compatibility', 'postgres.verification-scope', 'postgres.archive-trust', 'postgres.roles', 'source.key', 'source.storage', 'source.replica', 'file-system.source', 'file-system.target-writable']) {
      expect(precheckLabel(id), id).not.toMatch(/^Diğer kontrol/)
    }
    expect(precheckLabel('file-system.target-writable')).toBe('Hedef klasör yazma izni')
    expect(precheckLabel('unknown.check')).toBe('Diğer kontrol (unknown.check)')
  })

  it('does not claim replaced content may be lost when a failed restore only created a new database', () => {
    expect(targetStateDescription('PartiallyRestored', 'NewDatabase')).not.toMatch(/üzerine yazılan/)
    expect(targetStateDescription('PartiallyRestored', 'ReplaceExistingDatabase')).toMatch(/üzerine yazılan eski içerik/)
  })

  it('shows known warnings in Turkish and keeps unknown engine messages out of the summary', () => {
    const roles = precheckWarningText({ reasonCode: 'role-definitions-not-in-archive', message: 'Cluster role definitions are not included.' })
    expect(roles).toContain('Rol tanımları yedeğe dahil değildir')
    expect(precheckWarningText({ reasonCode: 'brand-new-code', message: 'Engine text' })).toBe('Bu kontrol bir uyarı bildirdi; teknik ayrıntıları inceleyin.')
  })

  it('keeps a restore at either inclusive edge of the day range and drops the neighbouring days', () => {
    const from = '2026-10-05T21:00:00.000Z'
    const to = '2026-10-06T20:59:59.999Z'
    const inRange = (createdAt: string) => restoreInDateRange({ createdAt }, from, to)
    expect(inRange('2026-10-05T21:00:00+00:00')).toBe(true)
    expect(inRange('2026-10-05T20:59:59.999Z')).toBe(false)
    expect(inRange('2026-10-06T23:59:59.999+03:00')).toBe(true)
    expect(inRange('2026-10-06T21:00:00Z')).toBe(false)
    expect(restoreInDateRange({ createdAt: '2026-10-06T12:00:00Z' }, from, '')).toBe(true)
    expect(restoreInDateRange({ createdAt: '2026-10-06T12:00:00Z' }, '', to)).toBe(true)
    expect(restoreInDateRange({ createdAt: '2026-10-07T12:00:00Z' }, '', to)).toBe(false)
  })
})
