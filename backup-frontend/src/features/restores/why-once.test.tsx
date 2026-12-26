import { describe, expect, it } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import { FileRestoreTargetStep } from './file-restore-target-step'

describe('file restore target step', () => {
  it('asks for the location and the overwrite choice in one card', () => {
    render(<FileRestoreTargetStep instancePrefix="t" originalAgent={undefined} isWindows={false} original={false} overwrite={false} precheckError={null} precheckRetryable={false} precheckStarting={false} restoreStarting={false} canCheck checkPanel={null} onLocationChange={() => undefined} onOverwriteChange={() => undefined} onBack={() => undefined} onContinue={() => undefined} />)
    const card = screen.getByRole('region', { name: 'Dosyalar nereye geri konsun?' })
    expect(screen.getAllByRole('heading', { level: 2 })).toHaveLength(1)
    expect(within(card).getByRole('radio', { name: 'Alternatif konum' })).toBeInTheDocument()
    expect(within(card).getByRole('checkbox', { name: 'Mevcut dosyaların üzerine yazmaya izin ver' })).toBeInTheDocument()
  })
})
