import { parseDay } from '../components/ui/calendar-day'
import { currentLocale, tx } from './i18n'

const MISSING = '-'

function localeNumber(value: number) {
  return value.toLocaleString(currentLocale(), { maximumFractionDigits: 2 })
}

export function formatBytes(bytes: number | null | undefined): string {
  if (bytes == null || !Number.isFinite(bytes)) return MISSING
  const value = Math.max(0, bytes)
  if (value >= 1_000_000_000_000_000) return `${localeNumber(Math.round(value / 10_000_000_000_000) / 100)} PB`
  if (value >= 1_000_000_000_000) return `${localeNumber(Math.round(value / 10_000_000_000) / 100)} TB`
  if (value >= 1_000_000_000) return `${localeNumber(Math.round(value / 10_000_000) / 100)} GB`
  const roundedMb = Math.round(value / 10_000) / 100
  if (value > 0 && roundedMb === 0) return value < 1000 ? `${value} B` : `${localeNumber(Math.round(value / 10) / 100)} KB`
  return roundedMb >= 1000 ? `${localeNumber(1)} GB` : `${localeNumber(roundedMb)} MB`
}

export function formatNumber(value: number | null | undefined, maximumFractionDigits = 0): string {
  if (value == null || !Number.isFinite(value)) return MISSING
  return value.toLocaleString(currentLocale(), { maximumFractionDigits })
}

export function formatPercent(value: number | null | undefined, options?: { maximumFractionDigits?: number; signed?: boolean }): string {
  if (value == null || !Number.isFinite(value)) return MISSING
  return new Intl.NumberFormat(currentLocale(), { style: 'percent', maximumFractionDigits: options?.maximumFractionDigits ?? 1, signDisplay: options?.signed ? 'always' : 'auto' }).format(value / 100)
}

export function formatSpeed(bytesPerSecond: number | null | undefined): string {
  if (bytesPerSecond == null || !Number.isFinite(bytesPerSecond)) return MISSING
  const mbit = Math.max(0, bytesPerSecond) / 125_000
  return `${mbit.toLocaleString(currentLocale(), { maximumFractionDigits: mbit < 10 ? 3 : 1 })} ${tx('Mbit/sn')}`
}

export function formatTimeOnly(value: string | null | undefined): string {
  return value != null && /^\d{2}:\d{2}(:\d{2})?$/.test(value) ? value.slice(0, 5) : MISSING
}

export function formatClockTime(value: string | number | Date | null | undefined): string {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(date) : MISSING
}
export function formatGigabytes(bytes: number | null | undefined, fallback = MISSING): string {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes)) return fallback
  return `${(Math.max(0, bytes) / 1_000_000_000).toLocaleString(currentLocale(), { maximumFractionDigits: 3 })} GB`
}

function toDate(value: string | number | Date | null | undefined): Date | null {
  if (value == null || value === '') return null
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? null : date
}

export function formatDateTime(value: string | number | Date | null | undefined, fallback = MISSING): string {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'medium', timeStyle: 'short', hourCycle: 'h23' }).format(date) : fallback
}

export function formatDateTimeInZone(value: string | number | Date | null | undefined, timeZone: string, fallback = MISSING): string {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'medium', timeStyle: 'short', timeZone, hourCycle: 'h23' }).format(date) : fallback
}
export function formatDateTimeWithSecondsInZone(value: string | number | Date | null | undefined, timeZone: string, fallback = MISSING): string {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'medium', timeStyle: 'medium', timeZone, hourCycle: 'h23' }).format(date) : fallback
}

export function formatDay(value: string | number | Date | null | undefined): string {
  const calendar = typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value) ? parseDay(value) : null
  const date = calendar ?? toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'full' }).format(date) : MISSING
}

export function formatDateOnly(value: string | number | Date | null | undefined, fallback = MISSING): string {
  const date = toDate(value)
  return date ? new Intl.DateTimeFormat(currentLocale(), { dateStyle: 'medium' }).format(date) : fallback
}

const relativeUnits: readonly [Intl.RelativeTimeFormatUnit, number][] = [
  ['year', 365 * 86_400], ['month', 30 * 86_400], ['day', 86_400], ['hour', 3600], ['minute', 60], ['second', 1],
]

export function formatRelativeTime(value: string | number | Date | null | undefined, now: Date = new Date()): string {
  const date = toDate(value)
  if (!date) return MISSING
  const seconds = (date.getTime() - now.getTime()) / 1000
  const [unit, size] = relativeUnits.find(([, size]) => Math.abs(seconds) >= size) ?? ['second', 1]
  if (unit === 'second') return new Intl.RelativeTimeFormat(currentLocale(), { numeric: 'auto' }).format(Math.abs(seconds) < 45 ? 0 : Math.trunc(seconds), unit)
  return new Intl.RelativeTimeFormat(currentLocale(), { numeric: 'always' }).format(Math.trunc(seconds / size), unit)
}

export function formatSeconds(seconds: number | null | undefined): string {
  if (seconds == null || !Number.isFinite(seconds)) return MISSING
  const total = Math.max(0, Math.round(seconds))
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  return tx("{0}{1} dk {2} sn", { "0": hours ? tx("{0} sa ", { "0": hours }) : '', "1": minutes, "2": total % 60 })
}

export function formatDuration(start?: string | null, end?: string | null): string {
  if (!start) return MISSING
  if (!end) return tx("{0} (devam ediyor)", { "0": formatSeconds(Math.max(0, (Date.now() - Date.parse(start)) / 1000)) })
  return formatSeconds(Math.max(0, (Date.parse(end) - Date.parse(start)) / 1000))
}
