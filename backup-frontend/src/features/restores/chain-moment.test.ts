import { describe, expect, it } from 'vitest'
import { dayBoundsInZone, parseTimeInput, resolveLocalTime, wallClock, zoneOffsetLabel, zoneOffsetMinutes } from './chain-moment'


describe('local time to the second', () => {
  it('accepts only whole seconds in HH:MM:SS', () => {
    expect(parseTimeInput('02:00:00')).toBe('02:00:00')
    expect(parseTimeInput('14:35:59')).toBe('14:35:59')
    expect(parseTimeInput('14:35:59.5')).toBeNull()
    expect(parseTimeInput('14:35')).toBeNull()
    expect(parseTimeInput('24:00:00')).toBeNull()
    expect(parseTimeInput('14:60:00')).toBeNull()
  })

  it('reads the schedule zone offset at an instant', () => {
    expect(zoneOffsetMinutes('2026-11-01T10:00:00Z', 'Europe/Istanbul')).toBe(180)
    expect(zoneOffsetLabel('2026-11-01T10:00:00Z', 'Europe/Istanbul')).toBe('UTC+03:00')
    expect(zoneOffsetMinutes('2026-01-15T10:00:00Z', 'America/New_York')).toBe(-300)
    expect(zoneOffsetMinutes('2026-07-15T10:00:00Z', 'America/New_York')).toBe(-240)
    expect(zoneOffsetMinutes('2026-11-01T10:00:00Z', 'Not/AZone')).toBeNull()
  })

  it('resolves a normal local second to one UTC instant', () => {
    const candidates = resolveLocalTime('2026-11-10', '14:35:12', 'Europe/Istanbul')
    expect(candidates).toHaveLength(1)
    expect(candidates[0]!.utc).toBe('2026-11-10T11:35:12.000Z')
    expect(candidates[0]!.label).toBe('UTC+03:00')
  })

  it('shows both offsets of a repeated hour and puts the earlier one first', () => {
    const candidates = resolveLocalTime('2026-11-01', '01:30:00', 'America/New_York')
    expect(candidates).toHaveLength(2)
    expect(candidates.map((candidate) => [candidate.utc, candidate.label])).toEqual([
      ['2026-11-01T05:30:00.000Z', 'UTC-04:00'],
      ['2026-11-01T06:30:00.000Z', 'UTC-05:00'],
    ])
  })

  it('offers no instant for a local time skipped by the spring change', () => {
    expect(resolveLocalTime('2026-03-08', '02:30:00', 'America/New_York')).toEqual([])
  })

  it('computes day bounds across a long and a short day', () => {
    expect(dayBoundsInZone('2026-11-01', 'America/New_York')).toEqual({
      fromUtc: '2026-11-01T04:00:00.000Z',
      toUtc: '2026-11-02T05:00:00.000Z',
    })
    expect(dayBoundsInZone('2026-03-08', 'America/New_York')).toEqual({
      fromUtc: '2026-03-08T05:00:00.000Z',
      toUtc: '2026-03-09T04:00:00.000Z',
    })
  })

  it('formats the wall clock of a UTC instant in the schedule zone', () => {
    expect(wallClock('2026-11-01T05:30:00Z', 'America/New_York')).toEqual({ day: '2026-11-01', time: '01:30:00' })
    expect(wallClock('2026-11-01T06:30:00Z', 'America/New_York')).toEqual({ day: '2026-11-01', time: '01:30:00' })
  })
})

