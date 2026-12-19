import { afterEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { statusLabel } from './status'

describe('backup type labels', () => {
  afterEach(() => changeLanguage('tr'))

  it('names full, differential and transaction log backups', () => {
    expect(statusLabel('backupType', 'Full')).toBe('Tam yedekleme')
    expect(statusLabel('backupType', 'Differential')).toBe('Fark yedeklemesi')
    expect(statusLabel('backupType', 'TransactionLog')).toBe('İşlem günlüğü yedeklemesi')
  })

  it('follows the interface language', () => {
    changeLanguage('en')
    expect(statusLabel('backupType', 'TransactionLog')).toBe('Transaction log backup')
  })
})
