import { dayParam } from './url-params'

const DAY_ZONE = 'Europe/Istanbul'

const DAY_MS = 86_400_000

const dayFormatter = new Intl.DateTimeFormat('en-US', {
  timeZone: DAY_ZONE, hourCycle: 'h23',
  year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit',
})

function zoneOffsetMs(instant: number): number {
  const parts = dayFormatter.formatToParts(instant)
  const value = (type: Intl.DateTimeFormatPartTypes) => Number(parts.find((part) => part.type === type)?.value)
  const local = Date.UTC(value('year'), value('month') - 1, value('day'), value('hour'), value('minute'), value('second'))
  return local - Math.floor(instant / 1000) * 1000
}

function dayStartMs(day: string): number {
  const midnight = Date.parse(`${day}T00:00:00.000Z`)
  const firstGuess = midnight - zoneOffsetMs(midnight)
  return midnight - zoneOffsetMs(firstGuess)
}

export function dayStartInstant(day: string): string | undefined {
  if (!dayParam(day)) return undefined
  return new Date(dayStartMs(day)).toISOString()
}

export function dayEndInstant(day: string): string | undefined {
  if (!dayParam(day)) return undefined
  const nextDay = new Date(Date.parse(`${day}T00:00:00.000Z`) + DAY_MS).toISOString().slice(0, 10)
  return new Date((dayParam(nextDay) ? dayStartMs(nextDay) : dayStartMs(day) + DAY_MS) - 1).toISOString()
}

export function withinRange(at: string, from: string, to: string): boolean {
  const instant = Date.parse(at)
  if (Number.isNaN(instant)) return false
  return (!from || instant >= Date.parse(from)) && (!to || instant <= Date.parse(to))
}
