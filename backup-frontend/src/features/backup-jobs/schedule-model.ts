export type ScheduleModel =
  | { kind: 'daily'; time: string }
  | { kind: 'days'; days: number[]; time: string }
  | { kind: 'hourly'; intervalHours: number; time: string }
  | { kind: 'minutes'; intervalMinutes: number }
  | { kind: 'custom' }

export const hourlyIntervals = [1, 2, 3, 4, 6, 8] as const
export const minuteIntervals = [5, 10, 15, 20, 30] as const
export const weekDays = [1, 2, 3, 4, 5, 6, 7] as const

const pad = (value: number) => String(value).padStart(2, '0')

function timeOf(hour: number, minute: number) {
  return `${pad(hour)}:${pad(minute)}`
}

function parseTime(text: string): { hour: number; minute: number } | null {
  const match = /^(\d{2}):(\d{2})$/.exec(text)
  if (!match) return null
  const hour = Number(match[1])
  const minute = Number(match[2])
  return hour < 24 && minute < 60 ? { hour, minute } : null
}

function readHourly(hourField: string, minute: number): ScheduleModel | null {
  if (hourField === '*') return { kind: 'hourly', intervalHours: 1, time: timeOf(0, minute) }
  const hours = hourField.split(',').map(Number)
  if (hours.length < 2 || hours.some(hour => !Number.isInteger(hour) || hour < 0 || hour > 23)) return null
  if (24 % hours.length) return null
  const interval = 24 / hours.length
  if (!hourlyIntervals.includes(interval as (typeof hourlyIntervals)[number])) return null
  const start = hours[0]!
  return hours.every((hour, index) => hour === (start + index * interval) % 24) ? { kind: 'hourly', intervalHours: interval, time: timeOf(start, minute) } : null
}

export function readSchedule(cron: string): ScheduleModel {
  const fields = cron.trim().split(/\s+/)
  if (fields.length !== 5) return { kind: 'custom' }
  const canonical = cron.trim().replace(/\s+/g, ' ')
  const minuteStep = /^\*\/(\d{1,2}) \* \* \* \*$/.exec(canonical)
  if (minuteStep) {
    const interval = Number(minuteStep[1])
    return minuteIntervals.includes(interval as (typeof minuteIntervals)[number]) ? { kind: 'minutes', intervalMinutes: interval } : { kind: 'custom' }
  }
  const hourStep = /^(\d{1,2}) \*\/(\d{1,2}) \* \* \*$/.exec(canonical)
  if (hourStep) {
    const minute = Number(hourStep[1])
    const interval = Number(hourStep[2])
    return minute <= 59 && hourlyIntervals.includes(interval as (typeof hourlyIntervals)[number])
      ? { kind: 'hourly', intervalHours: interval, time: timeOf(0, minute) } : { kind: 'custom' }
  }
  const [minuteField, hourField, dayOfMonth, month, dayOfWeek] = fields as [string, string, string, string, string]
  if (dayOfMonth !== '*' || month !== '*') return { kind: 'custom' }
  if (!/^\d{1,2}$/.test(minuteField)) return { kind: 'custom' }
  const minute = Number(minuteField)
  if (minute > 59) return { kind: 'custom' }
  const model = ((): ScheduleModel | null => {
    if (dayOfWeek === '*') {
      if (/^\d{1,2}$/.test(hourField)) {
        const hour = Number(hourField)
        return hour < 24 ? { kind: 'daily', time: timeOf(hour, minute) } : null
      }
      return readHourly(hourField, minute)
    }
    if (!/^\d{1,2}$/.test(hourField)) return null
    const hour = Number(hourField)
    if (hour > 23) return null
    const days: number[] = []
    for (const token of dayOfWeek.split(',')) {
      if (!/^\d$/.test(token)) return null
      const day = Number(token)
      if (day > 6) return null
      days.push(day === 0 ? 7 : day)
    }
    return days.length ? { kind: 'days', days: [...new Set(days)].sort((a, b) => a - b), time: timeOf(hour, minute) } : null
  })()
  return model && writeSchedule(model) === cron.trim().replace(/\s+/g, ' ') ? model : { kind: 'custom' }
}

export function writeSchedule(model: ScheduleModel): string | null {
  if (model.kind === 'minutes') return minuteIntervals.includes(model.intervalMinutes as (typeof minuteIntervals)[number]) ? `*/${model.intervalMinutes} * * * *` : null
  if (model.kind === 'custom') return null
  const time = parseTime(model.time)
  if (!time) return null
  if (model.kind === 'daily') return `${time.minute} ${time.hour} * * *`
  if (model.kind === 'days') {
    if (!model.days.length) return null
    const days = [...model.days].sort((a, b) => a - b).map(day => day % 7).join(',')
    return `${time.minute} ${time.hour} * * ${days}`
  }
  if (!hourlyIntervals.includes(model.intervalHours as (typeof hourlyIntervals)[number])) return null
  const hours = model.intervalHours === 1 ? '*'
    : Array.from({ length: 24 / model.intervalHours }, (_, index) => (time.hour + index * model.intervalHours) % 24).join(',')
  return `${time.minute} ${hours} * * *`
}

type ZoneParts = { year: number; month: number; day: number; hour: number; minute: number }

function zoneParts(date: Date, timeZone: string): ZoneParts {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(date)
  const value = (type: Intl.DateTimeFormatPartTypes) => Number(parts.find(part => part.type === type)?.value)
  return { year: value('year'), month: value('month'), day: value('day'), hour: value('hour'), minute: value('minute') }
}

function wallToInstant(year: number, month: number, day: number, hour: number, minute: number, timeZone: string): Date | null {
  const wanted = Date.UTC(year, month - 1, day, hour, minute)
  let guess = wanted
  for (let attempt = 0; attempt < 3; attempt++) {
    const parts = zoneParts(new Date(guess), timeZone)
    guess += wanted - Date.UTC(parts.year, parts.month - 1, parts.day, parts.hour, parts.minute)
  }
  const parts = zoneParts(new Date(guess), timeZone)
  if (parts.year === year && parts.month === month && parts.day === day && parts.hour === hour && parts.minute === minute) return new Date(guess)
  const wall = (value: ZoneParts) => Date.UTC(value.year, value.month - 1, value.day, value.hour, value.minute)
  for (let delta = -180; delta <= 240; delta++) {
    const probe = new Date(guess + delta * 60_000)
    if (wall(zoneParts(probe, timeZone)) > wanted) return probe
  }
  return null
}

function civilDay(year: number, month: number, day: number, offset: number) {
  const date = new Date(Date.UTC(year, month - 1, day + offset))
  return { year: date.getUTCFullYear(), month: date.getUTCMonth() + 1, day: date.getUTCDate() }
}

export function nextRun(cron: string, timeZone: string, now: Date): Date | null {
  const model = readSchedule(cron)
  if (model.kind === 'custom') return null
  if (model.kind === 'minutes') {
    try { zoneParts(now, timeZone) } catch { return null }
    const step = model.intervalMinutes * 60_000
    return new Date(Math.floor(now.getTime() / step) * step + step)
  }
  const time = parseTime(model.time)
  if (!time) return null
  let today: ZoneParts
  try { today = zoneParts(now, timeZone) } catch { return null }
  for (let offset = 0; offset <= 8; offset++) {
    const date = civilDay(today.year, today.month, today.day, offset)
    const weekday = new Date(Date.UTC(date.year, date.month - 1, date.day)).getUTCDay() || 7
    if (model.kind === 'days' && !model.days.includes(weekday)) continue
    const hours = model.kind !== 'hourly' ? [time.hour]
      : model.intervalHours === 1 ? Array.from({ length: 24 }, (_, hour) => hour)
      : Array.from({ length: 24 / model.intervalHours }, (_, index) => (time.hour + index * model.intervalHours) % 24)
    for (const hour of hours) {
      const instant = wallToInstant(date.year, date.month, date.day, hour, time.minute, timeZone)
      if (instant && instant > now) return instant
    }
  }
  return null
}
