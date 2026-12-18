import { screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { describe, expect, it } from 'vitest'
import { ProtectionLegend, ProtectionStrip } from './protection-strip'
import type { StripDay } from '@/features/dashboard/protection'

const days = Array.from({ length: 14 }, (_, index): StripDay => ({ date: `2026-11-${String(15 + index).padStart(2, '0')}`, status: index === 3 ? 'Failed' : 'Succeeded', attemptCount: 1 }))

describe('ProtectionStrip', () => {
  it('lists every day with a readable name and no interactive cells', () => {
    render(<ProtectionStrip days={days} jobName="Muhasebe" />)
    const list = screen.getByRole('list', { name: /Son 14 gün · Muhasebe/ })
    const cells = within(list).getAllByRole('listitem')
    expect(cells).toHaveLength(14)
    expect(cells[0]).toHaveAccessibleName(/alındı, 1 deneme/)
    expect(cells[3]).toHaveAccessibleName(/alınamadı, 1 deneme/)
    for (const cell of cells) {
      expect(cell).not.toHaveAttribute('tabindex')
      expect(cell).not.toHaveAttribute('onclick')
    }
    expect(list).toHaveClass('flex')
    expect(list).not.toHaveClass('flex-wrap')
  })

  it('explains every state once in the legend', () => {
    render(<ProtectionLegend />)
    const legend = screen.getByRole('list', { name: 'Gösterim' })
    for (const word of ['alındı', 'alınamadı', 'çalışıyor', 'yedek yoktu', 'iş yoktu']) expect(within(legend).getByText(word)).toBeVisible()
  })
})
