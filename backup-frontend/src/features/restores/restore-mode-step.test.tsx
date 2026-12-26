import { describe, expect, it, vi } from 'vitest'
import { act, screen } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { changeLanguage } from '@/lib/i18n/runtime'
import { RestoreModeStep } from './restore-mode-step'

const baseProps = {
  instancePrefix: 'test-restore',
  isPg: false,
  mode: 'NewDatabase' as const,
  targetDatabaseName: 'SalesDB_restored',
  databaseNameValid: true,
  discoveryData: undefined,
  discoveryError: null,
  discoveryQueryError: null,
  currentDiscovery: false,
  discoveryRetryable: false,
  discoveryStarting: false,
  discoveryScanning: false,
  precheckError: null,
  precheckRetryable: false,
  precheckBlocked: false,
  precheckStarting: false,
  restoreStarting: false,
  eligibleForRestore: true,
  targetValid: true,
  loginPending: false,
  checkPanel: null,
  target: <div className="min-w-0">target</div>,
  onSelectNewDatabase: vi.fn(),
  onSelectReplaceExisting: vi.fn(),
  onRefreshDiscovery: vi.fn(),
  changeDatabaseName: vi.fn(),
  onBack: vi.fn(),
  onContinue: vi.fn(),
}

describe('restore mode step', () => {
  it('renders both mode cards with wrappable text and no single-line truncation in TR and EN', async () => {
    await act(async () => { await changeLanguage('tr') })
    const { container } = render(<RestoreModeStep {...baseProps} />)
    const newCard = screen.getByRole('button', { name: /Yeni veritabanı/ })
    const replaceCard = screen.getByRole('button', { name: /Yerine geç/ })
    expect(newCard.querySelector('[data-slot="stable-text"]')).toBeNull()
    expect(replaceCard.querySelector('[data-slot="stable-text"]')).toBeNull()
    expect(newCard.className).toContain('whitespace-normal')
    expect(replaceCard.className).toContain('whitespace-normal')
    expect(newCard.className).toContain('min-w-0')
    expect(replaceCard.className).toContain('min-w-0')
    expect(newCard.closest('fieldset')?.className).toContain('min-w-0')
    expect(await axeViolations(container)).toEqual([])

    await act(async () => { await changeLanguage('en') })
    const enReplaceCard = screen.getByRole('button', { name: /Replace/ })
    expect(enReplaceCard.querySelector('[data-slot="stable-text"]')).toBeNull()
    await act(async () => { await changeLanguage('tr') })
  })
})
