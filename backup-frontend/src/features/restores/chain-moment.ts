import { parseDay } from '@/components/ui/calendar-day'
import { formatDateTimeInZone, formatDateTimeWithSecondsInZone } from '@/lib/format'
import type { RestorePointResolution } from './types'
function formatUtcOffset(offsetMinutes: number): string {
  const sign = offsetMinutes < 0 ? '-' : '+'
  const abs = Math.abs(offsetMinutes)
  return `UTC${sign}${String(Math.floor(abs / 60)).padStart(2, '0')}:${String(abs % 60).padStart(2, '0')}`
}

export interface LocalCandidate {
  readonly utc: string
  readonly offsetMinutes: number
  readonly label: string
}

export interface DayRange {
  readonly kind: 'range' | 'point' | 'full-day'
  readonly start: string
  readonly end: string
  readonly conservative: boolean
}

export interface DayGap {
  readonly from: string
  readonly to: string
  readonly reason: string
}

export interface DayBounds {
  readonly fromUtc: string
  readonly toUtc: string
}

export function isValidTimeZone(timeZone: string | null | undefined): timeZone is string {
  if (!timeZone) return false
  try {
    new Intl.DateTimeFormat('en-US', { timeZone })
    return true
  } catch {
    return false
  }
}

export function fullScheduleTimeZone(plan: { entries: readonly { backupType: string; schedule: { timeZone?: string | null } }[] } | null | undefined): string | null {
  const zone = plan?.entries.find((entry) => entry.backupType === 'Full')?.schedule.timeZone
  return isValidTimeZone(zone) ? zone : null
}

export function parseTimeInput(value: string): string | null {
  const match = /^(\d{2}):(\d{2}):(\d{2})$/.exec(value.trim())
  if (!match) return null
  const [, hours, minutes, seconds] = match
  if (Number(hours) > 23 || Number(minutes) > 59 || Number(seconds) > 59) return null
  return `${hours}:${minutes}:${seconds}`
}

export function zoneOffsetMinutes(instant: Date | string, timeZone: string): number | null {
  if (!isValidTimeZone(timeZone)) return null
  const name = new Intl.DateTimeFormat('en-US', { timeZone, timeZoneName: 'longOffset' })
    .formatToParts(typeof instant === 'string' ? new Date(instant) : instant)
    .find((part) => part.type === 'timeZoneName')?.value ?? ''
  const match = /^GMT([+-])(\d{2}):(\d{2})$/.exec(name)
  if (!match) return null
  const minutes = Number(match[2]) * 60 + Number(match[3])
  return match[1] === '-' ? -minutes : minutes
}

export function zoneOffsetLabel(instant: Date | string, timeZone: string): string | null {
  const offset = zoneOffsetMinutes(instant, timeZone)
  return offset === null ? null : formatUtcOffset(offset)
}

export const emptyResolution: RestorePointResolution = { paths: [], target: null, restoreOnlyByDownload: false }

export function formatInstant(instant: string, timeZone: string): string {
  const offset = zoneOffsetLabel(instant, timeZone)
  return offset ? `${formatDateTimeInZone(instant, timeZone)} (${offset})` : formatDateTimeInZone(instant, timeZone)
}
export function formatInstantWithSeconds(instant: string, timeZone: string): string {
  const offset = zoneOffsetLabel(instant, timeZone)
  const text = formatDateTimeWithSecondsInZone(instant, timeZone)
  return offset ? `${text} (${offset})` : text
}

export function wallClock(instant: Date | string, timeZone: string): { day: string; time: string } {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone, hourCycle: 'h23',
    year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', second: '2-digit',
  }).formatToParts(typeof instant === 'string' ? new Date(instant) : instant)
  const value = (type: string) => parts.find((part) => part.type === type)!.value
  return {
    day: `${value('year')}-${value('month')}-${value('day')}`,
    time: `${value('hour')}:${value('minute')}:${value('second')}`,
  }
}

export function resolveLocalTime(day: string, time: string, timeZone: string): LocalCandidate[] {
  const parsed = parseTimeInput(time)
  if (!parsed || !parseDay(day) || !isValidTimeZone(timeZone)) return []
  const [year, month, date] = day.split('-').map(Number)
  const [hours, minutes, seconds] = parsed.split(':').map(Number)
  const wallMs = Date.UTC(year!, month! - 1, date!, hours, minutes, seconds)
  const offsets = new Set<number>()
  for (let hoursOffset = -14; hoursOffset <= 14; hoursOffset += 2) {
    const offset = zoneOffsetMinutes(new Date(wallMs + hoursOffset * 3_600_000), timeZone)
    if (offset !== null) offsets.add(offset)
  }
  const found = new Map<string, LocalCandidate>()
  for (const offset of offsets) {
    const instant = new Date(wallMs - offset * 60_000)
    const clock = wallClock(instant, timeZone)
    if (clock.day !== day || clock.time !== parsed) continue
    found.set(instant.toISOString(), { utc: instant.toISOString(), offsetMinutes: offset, label: formatUtcOffset(offset) })
  }
  return [...found.values()].sort((left, right) => Date.parse(left.utc) - Date.parse(right.utc))
}

function nextDay(day: string): string {
  const [year, month, date] = day.split('-').map(Number)
  return new Date(Date.UTC(year!, month! - 1, date! + 1)).toISOString().slice(0, 10)
}

function localDayBoundary(day: string, timeZone: string, pick: 'earliest' | 'latest'): string | null {
  const midnight = resolveLocalTime(day, '00:00:00', timeZone)
  if (midnight.length > 0) return pick === 'earliest' ? midnight[0]!.utc : midnight.at(-1)!.utc
  for (const hour of [1, 2, 3]) {
    const shifted = resolveLocalTime(day, `${String(hour).padStart(2, '0')}:00:00`, timeZone)
    if (shifted.length > 0) return shifted[0]!.utc
  }
  return null
}

export function dayBoundsInZone(day: string, timeZone: string): DayBounds | null {
  if (!parseDay(day) || !isValidTimeZone(timeZone)) return null
  const fromUtc = localDayBoundary(day, timeZone, 'earliest')
  const toUtc = localDayBoundary(nextDay(day), timeZone, 'latest')
  return fromUtc && toUtc ? { fromUtc, toUtc } : null
}

interface ApiRange {
  readonly earliestAt: number
  readonly latestAt: number
  readonly conservative: boolean
}

function apiRanges(resolution: RestorePointResolution): ApiRange[] {
  const all = resolution.paths.flatMap((path) => path.ranges.map((range) => ({
    earliestAt: Date.parse(range.earliestAt),
    latestAt: Date.parse(range.latestAt),
    conservative: path.latestIsConservative && Math.floor(Date.parse(range.latestAt) / 1000) === Math.floor(Date.parse(path.latestAt) / 1000),
  }))).sort((left, right) => left.earliestAt - right.earliestAt || left.latestAt - right.latestAt)
  const merged: ApiRange[] = []
  for (const range of all) {
    const last = merged.at(-1)
    if (last && range.earliestAt <= last.latestAt) {
      merged[merged.length - 1] = {
        earliestAt: last.earliestAt,
        latestAt: Math.max(last.latestAt, range.latestAt),
        conservative: last.conservative || range.conservative,
      }
    } else merged.push(range)
  }
  return merged
}

function dayTime(instant: number, timeZone: string, dayEnd: number): string {
  return instant >= dayEnd ? 'gün sonu' : wallClock(new Date(instant), timeZone).time
}

export function dayRangesFromResolution(resolution: RestorePointResolution, day: string, timeZone: string): { ranges: DayRange[]; gaps: DayGap[] } {
  const bounds = dayBoundsInZone(day, timeZone)
  if (!bounds || !isValidTimeZone(timeZone)) return { ranges: [], gaps: [] }
  const from = Date.parse(bounds.fromUtc)
  const to = Date.parse(bounds.toUtc)
  const ranges: DayRange[] = []
  for (const range of apiRanges(resolution)) {
    const start = Math.max(range.earliestAt, from)
    const end = Math.min(range.latestAt, to)
    if (end < start || (end === start && !(range.earliestAt === range.latestAt && start > from && end < to))) continue
    const isPoint = range.earliestAt === range.latestAt
    const fullDay = start === from && end === to && range.earliestAt <= from && range.latestAt >= to
    ranges.push({
      kind: fullDay ? 'full-day' : isPoint ? 'point' : 'range',
      start: fullDay ? '' : dayTime(start, timeZone, to),
      end: fullDay ? '' : isPoint ? dayTime(start, timeZone, to) : dayTime(end, timeZone, to),
      conservative: range.conservative && end >= range.latestAt,
    })
  }
  const gaps: DayGap[] = []
  for (const item of resolution.paths) {
    for (const excluded of item.excludedRanges) {
      const start = Math.max(Date.parse(excluded.fromAt), from)
      const end = Math.min(Date.parse(excluded.toAt), to)
      if (end > start) gaps.push({ from: dayTime(start, timeZone, to), to: dayTime(end, timeZone, to), reason: excluded.reason })
    }
  }
  return { ranges, gaps: gaps.sort((left, right) => left.from.localeCompare(right.from)) }
}

export function markedDays(resolution: RestorePointResolution, timeZone: string): Set<string> {
  const days = new Set<string>()
  if (!isValidTimeZone(timeZone)) return days
  for (const range of apiRanges(resolution)) {
    let current = wallClock(new Date(range.earliestAt), timeZone).day
    const last = wallClock(new Date(range.latestAt), timeZone).day
    let guard = 0
    while (current <= last && guard++ < 400) {
      const bounds = dayBoundsInZone(current, timeZone)
      if (bounds && Date.parse(bounds.fromUtc) < range.latestAt) days.add(current)
      current = nextDay(current)
    }
  }
  return days
}
