import { describe, expect, it } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import { FileRestoreTargetStep } from './file-restore-target-step'

describe('file restore target step', () => {
  it('shows the ready restore folder without a location or overwrite choice in one card', () => {
    render(<FileRestoreTargetStep readyRestorePath="/var/lib/backup-platform-agent/restored" precheckError={null} precheckRetryable={false} precheckStarting={false} restoreStarting={false} canCheck checkPanel={null} onBack={() => undefined} onContinue={() => undefined} />)
    const card = screen.getByRole('region', { name: 'Dosyalar nereye geri konsun?' })
    expect(screen.getAllByRole('heading', { level: 2 })).toHaveLength(1)
    expect(within(card).getByText('/var/lib/backup-platform-agent/restored')).toBeInTheDocument()
    expect(within(card).queryByRole('radio')).not.toBeInTheDocument()
    expect(within(card).queryByRole('checkbox')).not.toBeInTheDocument()
  })
})
