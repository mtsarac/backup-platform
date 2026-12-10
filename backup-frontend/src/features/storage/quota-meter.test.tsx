import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import { QuotaMeter } from './quota-meter'

describe('QuotaMeter', () => {
  it('reports a zero limit as blocked, not as an undefined one', () => {
    render(<QuotaMeter usedBytes={0} reservedBytes={0} limitBytes={0} state="OverQuota" />)
    expect(screen.getByText('Kota 0; yeni yedekleme başlatılamaz.')).toBeVisible()
  })

  it('still reports a missing limit as undefined', () => {
    render(<QuotaMeter usedBytes={0} reservedBytes={0} limitBytes={null} state="Unlimited" />)
    expect(screen.getByText(/Limit tanımlı değil/)).toBeVisible()
  })
})
