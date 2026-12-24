import { describe, expect, it } from 'vitest'
import { nextRun, readSchedule, writeSchedule, type ScheduleModel } from './schedule-model'

const NOW = new Date('2026-12-16T12:00:00Z')

describe('reading a cron expression', () => {
  it('reads every day', () => {
    expect(readSchedule('0 2 * * *')).toEqual({ kind: 'daily', time: '02:00' })
  })

  it('reads selected days', () => {
    expect(readSchedule('30 14 * * 1,3,5')).toEqual({ kind: 'days', days: [1, 3, 5], time: '14:30' })
  })

  it('reads an hourly interval', () => {
    expect(readSchedule('0 2,8,14,20 * * *')).toEqual({ kind: 'hourly', intervalHours: 6, time: '02:00' })
    expect(readSchedule('15 * * * *')).toEqual({ kind: 'hourly', intervalHours: 1, time: '00:15' })
  })

  it('reads the default step expressions for differential and log schedules', () => {
    expect(readSchedule('0 */6 * * *')).toEqual({ kind: 'hourly', intervalHours: 6, time: '00:00' })
    expect(readSchedule('*/15 * * * *')).toEqual({ kind: 'minutes', intervalMinutes: 15 })
  })

  it.each(['0 8,20 * * *', '0 8-23/2 * * *', '0 2-23/6 * * *', '0 2 * * 1-5', '0 0 1 * *'])('keeps %s as a custom schedule', cron => {
    expect(readSchedule(cron)).toEqual({ kind: 'custom' })
  })
})

describe('writing a schedule', () => {
  it.each<[ScheduleModel, string]>([
    [{ kind: 'daily', time: '02:00' }, '0 2 * * *'],
    [{ kind: 'days', days: [1, 3, 5], time: '14:30' }, '30 14 * * 1,3,5'],
    [{ kind: 'days', days: [7, 1], time: '09:05' }, '5 9 * * 1,0'],
    [{ kind: 'hourly', intervalHours: 6, time: '02:00' }, '0 2,8,14,20 * * *'],
    [{ kind: 'hourly', intervalHours: 1, time: '02:00' }, '0 * * * *'],
  ])('writes %o as %s', (model, cron) => {
    expect(writeSchedule(model)).toBe(cron)
  })

  it('cannot write selected days with no day chosen', () => {
    expect(writeSchedule({ kind: 'days', days: [], time: '02:00' })).toBeNull()
  })

  it('writes a minute interval', () => {
    expect(writeSchedule({ kind: 'minutes', intervalMinutes: 15 })).toBe('*/15 * * * *')
    expect(writeSchedule(readSchedule('*/15 * * * *'))).toBe('*/15 * * * *')
  })

  it.each(['0 2 * * *', '30 14 * * 1,3,5', '0 2,8,14,20 * * *', '0 * * * *'])('round-trips %s unchanged', cron => {
    expect(writeSchedule(readSchedule(cron))).toBe(cron)
  })

  it('reopens selected days with the same schedule and the same next run', () => {
    const model: ScheduleModel = { kind: 'days', days: [1, 3, 5], time: '14:30' }
    const cron = writeSchedule(model)!
    expect(readSchedule(cron)).toEqual(model)
    expect(nextRun(cron, 'Europe/Istanbul', NOW)).toEqual(nextRun('30 14 * * 1,3,5', 'Europe/Istanbul', NOW))
  })

  it('does not rewrite a custom expression', () => {
    expect(writeSchedule(readSchedule('0 8,20 * * *'))).toBeNull()
  })
})

describe('the next run', () => {
  it.each([
    ['0 2 * * *', 'Europe/Istanbul', '2026-12-16T23:00:00.000Z'],
    ['30 14 * * 1,3,5', 'Europe/Istanbul', '2026-12-18T11:30:00.000Z'],
    ['0 2,8,14,20 * * *', 'Europe/Istanbul', '2026-12-16T17:00:00.000Z'],
    ['0 9 * * *', 'America/New_York', '2026-12-16T14:00:00.000Z'],
    ['0 2 * * *', 'UTC', '2026-12-17T02:00:00.000Z'],
  ])('of %s in %s is %s', (cron, timeZone, expected) => {
    expect(nextRun(cron, timeZone, NOW)?.toISOString()).toBe(expected)
  })

  it('previews the next run of the default step schedules', () => {
    expect(nextRun('0 */6 * * *', 'UTC', NOW)?.toISOString()).toBe('2026-12-16T18:00:00.000Z')
    expect(nextRun('*/15 * * * *', 'UTC', NOW)?.toISOString()).toBe('2026-12-16T12:15:00.000Z')
  })

  it('moves a time inside the spring-forward gap to the first run after it', () => {
    expect(nextRun('30 2 * * *', 'America/New_York', new Date('2026-03-08T00:00:00Z'))?.toISOString()).toBe('2026-03-08T07:00:00.000Z')
  })

  it('is not previewed for a custom schedule', () => {
    expect(nextRun('0 8,20 * * *', 'Europe/Istanbul', NOW)).toBeNull()
  })
})
