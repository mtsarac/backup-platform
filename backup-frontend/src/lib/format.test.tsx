import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import { RelativeTime } from '@/components/data/relative-time'
import { changeLanguage } from '@/lib/i18n/runtime'
import { formatBytes, formatDateTime, formatDuration, formatNumber, formatPercent, formatRelativeTime, formatSeconds, formatSpeed, formatTimeOnly } from './format'

const now = new Date('2026-10-06T12:00:00Z')

describe('formatBytes', () => {
  it('picks the unit whose number is at least one', () => {
    expect(formatBytes(5_500_000_000)).toBe('5,5 GB')
    expect(formatBytes(500_000_000)).toBe('500 MB')
    expect(formatBytes(250_000)).toBe('250 KB')
    expect(formatBytes(28_710)).toBe('28,71 KB')
    expect(formatBytes(4868)).toBe('4,87 KB')
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(0)).toBe('0 B')
    expect(formatBytes(-5)).toBe('0 B')
  })

  it('promotes values that round to the next unit', () => {
    expect(formatBytes(999_994)).toBe('999,99 KB')
    expect(formatBytes(999_999)).toBe('1 MB')
    expect(formatBytes(999_999_999)).toBe('1 GB')
  })

  it('follows the interface language', () => {
    changeLanguage('en')
    expect(formatBytes(5_500_000_000)).toBe('5.5 GB')
  })
})

describe('formatRelativeTime', () => {
  it('reads recency in everyday Turkish', () => {
    expect(formatRelativeTime('2026-10-06T09:00:00Z', now)).toBe('3 saat önce')
    expect(formatRelativeTime('2026-10-04T12:00:00Z', now)).toBe('2 gün önce')
    expect(formatRelativeTime('2026-10-06T11:55:00Z', now)).toBe('5 dakika önce')
    expect(formatRelativeTime('2026-10-06T15:00:00Z', now)).toBe('3 saat sonra')
    expect(formatRelativeTime('2026-10-06T11:59:50Z', now)).toBe('şimdi')
    expect(formatRelativeTime('2026-10-06T11:58:00Z', now)).toBe('2 dakika önce')
  })

  it('reads recency in English when the language is switched', () => {
    changeLanguage('en')
    expect(formatRelativeTime('2026-10-06T09:00:00Z', now)).toBe('3 hours ago')
  })

  it('shows a dash for a missing or invalid time', () => {
    expect(formatRelativeTime(null, now)).toBe('-')
    expect(formatRelativeTime('not a date', now)).toBe('-')
  })
})

describe('formatDateTime', () => {
  it('gives one exact date and time, or the fallback when missing', () => {
    expect(formatDateTime('2026-10-06T09:30:00Z')).toMatch(/2026/)
    expect(formatDateTime(undefined)).toBe('-')
    expect(formatDateTime(null, 'Henüz bildirilmedi')).toBe('Henüz bildirilmedi')
  })
})

describe('formatDuration', () => {
  it('formats elapsed time between two instants', () => {
    expect(formatDuration(null, null)).toBe('-')
    expect(formatDuration('2026-10-06T10:00:00Z', '2026-10-06T11:02:03Z')).toBe('1 sa 2 dk 3 sn')
    expect(formatSeconds(75)).toBe('1 dk 15 sn')
  })
})

describe('RelativeTime', () => {
  it('shows the recency and keeps the exact time available on hover', () => {
    const at = new Date(Date.now() - 3 * 3_600_000).toISOString()
    render(<RelativeTime value={at} />)
    const time = screen.getByText('3 saat önce')
    expect(time).toHaveAttribute('title', formatDateTime(at))
    expect(time).toHaveAttribute('datetime', at)
  })

  it('renders a dash when there is no time', () => {
    render(<RelativeTime value={null} />)
    expect(screen.getByText('-')).toBeInTheDocument()
  })
})

describe('missing, zero and very large values', () => {
  it('shows a dash for missing or unusable sizes, never zero or NaN', () => {
    expect(formatBytes(null)).toBe('-')
    expect(formatBytes(undefined)).toBe('-')
    expect(formatBytes(Number.NaN)).toBe('-')
    expect(formatSeconds(Number.NaN)).toBe('-')
    expect(formatDuration('not a date', '2026-10-06T11:00:00Z')).toBe('-')
    expect(formatDuration('2026-10-06T10:00:00Z', 'not a date')).toBe('-')
    expect(formatDateTime('not a date')).toBe('-')
  })

  it('keeps a measured zero as zero', () => {
    expect(formatBytes(0)).toBe('0 B')
    expect(formatNumber(0)).toBe('0')
    expect(formatPercent(0)).toBe('%0')
    expect(formatSpeed(0)).toBe('0 Mbit/sn')
    expect(formatSeconds(0)).toBe('0 dk 0 sn')
  })

  it('reads very large sizes in TB and PB', () => {
    expect(formatBytes(1_000_000_000_000)).toBe('1 TB')
    expect(formatBytes(5_500_000_000_000)).toBe('5,5 TB')
    expect(formatBytes(2_500_000_000_000_000)).toBe('2,5 PB')
  })
})

describe('formatNumber', () => {
  it('groups exact numbers in the interface language', () => {
    expect(formatNumber(1_000_000)).toBe('1.000.000')
    expect(formatNumber(null)).toBe('-')
    expect(formatNumber(Number.NaN)).toBe('-')
  })

  it('groups with English separators', () => {
    changeLanguage('en')
    expect(formatNumber(1_000_000)).toBe('1,000,000')
  })
})

describe('formatPercent', () => {
  it('places the percent sign for Turkish and rounds as asked', () => {
    expect(formatPercent(42.5)).toBe('%42,5')
    expect(formatPercent(35, { maximumFractionDigits: 0 })).toBe('%35')
    expect(formatPercent(123456.7)).toBe('%123.456,7')
    expect(formatPercent(null)).toBe('-')
  })

  it('can always show the sign for a deviation', () => {
    expect(formatPercent(12.34, { signed: true })).toBe('+%12,3')
    expect(formatPercent(-12.34, { signed: true })).toBe('-%12,3')
  })

  it('places the percent sign for English', () => {
    changeLanguage('en')
    expect(formatPercent(42.5)).toBe('42.5%')
    expect(formatPercent(12.34, { signed: true })).toBe('+12.3%')
  })
})

describe('formatSpeed', () => {
  it('reads Mbit per second in everyday precision', () => {
    expect(formatSpeed(16_000)).toBe('0,128 Mbit/sn')
    expect(formatSpeed(1_250_000)).toBe('10 Mbit/sn')
    expect(formatSpeed(100_000_000_000)).toBe('800.000 Mbit/sn')
    expect(formatSpeed(null)).toBe('-')
    expect(formatSpeed(Number.NaN)).toBe('-')
  })

  it('reads Mbit/s in English', () => {
    changeLanguage('en')
    expect(formatSpeed(125_000)).toBe('1 Mbit/s')
  })
})

describe('formatTimeOnly', () => {
  it('keeps the hour and minute of a stored wall-clock time', () => {
    expect(formatTimeOnly('09:30:00')).toBe('09:30')
    expect(formatTimeOnly('09:30')).toBe('09:30')
    expect(formatTimeOnly(null)).toBe('-')
    expect(formatTimeOnly('')).toBe('-')
    expect(formatTimeOnly('9:30')).toBe('-')
  })
})
