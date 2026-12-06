import { describe, expect, it } from 'vitest'
import { allocatedPercent } from './format'
import { formatBytes } from '@/lib/format'

describe('storage formatting rules', () => {
  it('converts bytes to decimal GB and MB; a non-empty size under 0.01 MB keeps a smaller unit', () => {
    expect(formatBytes(1_000_000_000)).toBe('1 GB')
    expect(formatBytes(5_500_000_000)).toBe('5,5 GB')
    expect(formatBytes(10_000_000_000)).toBe('10 GB')
    expect(formatBytes(500_000_000)).toBe('500 MB')
    expect(formatBytes(250_000)).toBe('0,25 MB')
    expect(formatBytes(500)).toBe('500 B')
    expect(formatBytes(0)).toBe('0 MB')
  })

  it('formats capacity with MB as smallest unit', () => {
    expect(formatBytes(1_000_000_000)).toBe('1 GB')
    expect(formatBytes(500_000_000)).toBe('500 MB')
    expect(formatBytes(0)).toBe('0 MB')
  })

  it('calculates allocated percent accurately against limits', () => {
    expect(allocatedPercent(100, 0, null)).toBeNull()
    expect(allocatedPercent(0, 0, null)).toBeNull()

    expect(allocatedPercent(0, 0, 1_000_000_000)).toBe(0)

    expect(allocatedPercent(400_000_000, 100_000_000, 1_000_000_000)).toBe(50)

    expect(allocatedPercent(1_000_000_000, 0, 1_000_000_000)).toBe(100)

    expect(allocatedPercent(1_200_000_000, 0, 1_000_000_000)).toBe(100)

    expect(allocatedPercent(999_000_000, 0, 1_000_000_000)).toBe(99)
  })
})
