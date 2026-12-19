import { describe, expect, it } from 'vitest'
import { dayEndInstant, dayStartInstant, withinRange } from './day-range'

describe('Istanbul day boundaries', () => {
  it('maps a day to its inclusive UTC range', () => {
    expect(dayStartInstant('')).toBeUndefined()
    expect(dayEndInstant('')).toBeUndefined()
    expect(dayStartInstant('2026-02-31')).toBeUndefined()
    expect(dayStartInstant('2026-10-06')).toBe('2026-10-05T21:00:00.000Z')
    expect(dayEndInstant('2026-10-06')).toBe('2026-10-06T20:59:59.999Z')
    expect(dayEndInstant('9999-12-31')).toBe('9999-12-31T20:59:59.999Z')
  })

  it('uses the offset in force on that day, including historic summer time', () => {
    expect(dayStartInstant('2015-01-15')).toBe('2015-01-14T22:00:00.000Z')
    expect(dayEndInstant('2015-01-15')).toBe('2015-01-15T21:59:59.999Z')
    expect(dayStartInstant('2015-07-15')).toBe('2015-07-14T21:00:00.000Z')
  })

  it('keeps the fixed Istanbul offset explicit in the expected UTC instants', () => {
    expect(dayStartInstant('2026-01-15')).toBe('2026-01-14T21:00:00.000Z')
    expect(dayEndInstant('2026-01-15')).toBe('2026-01-15T20:59:59.999Z')
    expect(dayStartInstant('2026-07-15')).toBe('2026-07-14T21:00:00.000Z')
  })
})

describe('inclusive instant range', () => {
  const from = dayStartInstant('2026-10-06')!
  const to = dayEndInstant('2026-10-06')!

  it('includes both edges and excludes the neighbouring days', () => {
    expect(withinRange('2026-10-05T21:00:00Z', from, to)).toBe(true)
    expect(withinRange('2026-10-05T20:59:59.999Z', from, to)).toBe(false)
    expect(withinRange('2026-10-06T20:59:59.999Z', from, to)).toBe(true)
    expect(withinRange('2026-10-06T21:00:00Z', from, to)).toBe(false)
  })

  it('compares instants, not their written offset', () => {
    expect(withinRange('2026-10-06T23:30:00+03:00', from, to)).toBe(true)
    expect(withinRange('2026-10-06T21:00:00+00:00', from, to)).toBe(false)
  })

  it('keeps one-sided bounds valid', () => {
    expect(withinRange('2026-10-06T12:00:00Z', from, '')).toBe(true)
    expect(withinRange('2026-10-06T12:00:00Z', '', to)).toBe(true)
    expect(withinRange('2026-10-07T12:00:00Z', '', to)).toBe(false)
    expect(withinRange('2026-10-05T12:00:00Z', from, '')).toBe(false)
  })
})
