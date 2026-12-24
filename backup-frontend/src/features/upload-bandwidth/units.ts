import { currentLocale, tx } from '@/lib/i18n'
const BYTES_PER_MBIT = 125_000

export function formatBandwidth(bytesPerSecond: number): string {
  const mbit = bytesPerSecond / BYTES_PER_MBIT
  return `${mbit.toLocaleString(currentLocale(), { maximumFractionDigits: mbit < 10 ? 3 : 1 })} ${tx('Mbit/sn')}`
}

export function formatExactRate(bytesPerSecond: number): string {
  return `${bytesPerSecond.toLocaleString(currentLocale())} ${tx('B/sn')}`
}

export const toInput = (bytesPerSecond: number) => String(bytesPerSecond / BYTES_PER_MBIT)

export type BandwidthParseResult = { bytesPerSecond: number } | { error: 'invalid' | 'out_of_range' }

export function parseBandwidth(text: string, minimum: number, maximum: number): BandwidthParseResult {
  const match = /^(\d{1,15})(?:[.,](\d{1,6}))?$/.exec(text.trim())
  if (!match) return { error: 'invalid' }
  const decimals = match[2] ?? ''
  const scaled = BigInt(match[1] + decimals) * BigInt(BYTES_PER_MBIT)
  const divisor = 10n ** BigInt(decimals.length)
  if (scaled % divisor !== 0n) return { error: 'invalid' }
  const bytes = scaled / divisor
  if (bytes < BigInt(minimum) || bytes > BigInt(maximum)) return { error: 'out_of_range' }
  return { bytesPerSecond: Number(bytes) }
}

export function bandwidthErrorMessage(error: 'invalid' | 'out_of_range', minimum: number, maximum: number) {
  return error === 'invalid'
    ? tx('Değeri sayı olarak girin (en fazla 6 ondalık basamak); sonuç tam bayt/sn olmalıdır.')
    : tx("Hız {0} ile {1} arasında olmalıdır.", { "0": formatBandwidth(minimum), "1": formatBandwidth(maximum) })
}
