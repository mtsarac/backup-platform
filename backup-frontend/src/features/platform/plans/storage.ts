import { currentLocale, tx } from '@/lib/i18n'
import { formatNumber } from '@/lib/format'
export const BYTES_PER_GB = 1_000_000_000
export const MAX_STORAGE_BYTES = 1_000_000_000_000_000
const BYTES_PER_MILLI_GB = 1_000_000
const MAX_WHOLE_GB = MAX_STORAGE_BYTES / BYTES_PER_GB



function fraction(bytes: number) {
  return String(bytes % BYTES_PER_GB).padStart(9, '0').replace(/0+$/, '')
}

function wholeGb(bytes: number) {
  return (bytes - (bytes % BYTES_PER_GB)) / BYTES_PER_GB
}

export function formatGb(bytes: number | null): string {
  if (bytes === null) return tx('Limitsiz')
  const digits = fraction(bytes)
  return `${formatNumber(wholeGb(bytes))}${digits ? `${currentLocale() === 'tr-TR' ? ',' : '.'}${digits}` : ''} GB`
}

export function formatExactBytes(bytes: number): string {
  return tx("{0} bayt", { "0": formatNumber(bytes) })
}

export function toGbInput(bytes: number): string {
  const digits = fraction(bytes)
  return `${wholeGb(bytes)}${digits ? `${currentLocale() === 'tr-TR' ? ',' : '.'}${digits}` : ''}`
}

export type GbParseResult = { bytes: number } | { error: 'invalid' | 'out_of_range' }

export function parseGb(text: string): GbParseResult {
  const match = /^(\d{1,9})(?:[.,](\d{1,3}))?$/.exec(text.trim())
  if (!match) return { error: 'invalid' }
  const whole = Number(match[1])
  if (whole > MAX_WHOLE_GB) return { error: 'out_of_range' }
  const bytes = whole * BYTES_PER_GB + Number((match[2] ?? '').padEnd(3, '0')) * BYTES_PER_MILLI_GB
  if (bytes <= 0 || bytes > MAX_STORAGE_BYTES) return { error: 'out_of_range' }
  return { bytes }
}

export function gbErrorMessage(error: 'invalid' | 'out_of_range') {
  return error === 'invalid'
    ? tx('Boyutu GB cinsinden, en fazla 3 ondalık basamakla girin (örn. 2,5).')
    : tx('Boyut 0’dan büyük ve en fazla 1.000.000 GB olmalıdır.')
}
