import { describe, expect, it } from 'vitest'
import { dayRangesFromResolution, markedDays } from './chain-moment'
import type { RestorePointResolution, RestorePointRange } from './types'

function resolution(ranges: RestorePointRange[][], excludedRanges: { fromAt: string; toAt: string; reason: string }[] = []): RestorePointResolution {
  return {
    paths: ranges.map((pathRanges, index) => ({
      chainId: `chain-${index}`, anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1',
      kind: 'LogBacked' as const,
      earliestAt: pathRanges[0]?.earliestAt ?? '2026-12-24T00:00:00Z',
      latestAt: pathRanges.at(-1)?.latestAt ?? '2026-12-24T00:00:00Z',
      latestIsConservative: false, memberCount: 2, brokenReason: null, members: [], points: [],
      excludedRanges, ranges: pathRanges,
    })),
    target: null, restoreOnlyByDownload: false,
  }
}

describe('plain-language ranges from API ranges', () => {
  it('says all day for a fully covered day ending at the next midnight', () => {
    const data = resolution([[{ earliestAt: '2026-12-23T21:00:00Z', latestAt: '2026-12-24T21:00:00Z' }]])
    const day = dayRangesFromResolution(data, '2026-12-24', 'Europe/Istanbul')
    expect(day.ranges).toEqual([{ kind: 'full-day', start: '', end: '', conservative: false, dataOnly: false }])
  })

  it('shows only the discrete points of a full plus differential path without logs', () => {
    const data = resolution([[
      { earliestAt: '2026-12-23T23:00:00Z', latestAt: '2026-12-23T23:00:00Z' },
      { earliestAt: '2026-12-24T05:00:00Z', latestAt: '2026-12-24T05:00:00Z' },
    ]])
    const day = dayRangesFromResolution(data, '2026-12-24', 'Europe/Istanbul')
    expect(day.ranges.map((range) => range.kind)).toEqual(['point', 'point'])
    expect(day.ranges[0]!.start).toBe('02:00:00')
    expect(day.ranges[1]!.start).toBe('08:00:00')
  })

  it('ends the first day with gün sonu and starts the next with 00:00 across midnight', () => {
    const data = resolution([[{ earliestAt: '2026-12-23T23:00:00Z', latestAt: '2026-12-24T23:00:00Z' }]])
    expect(dayRangesFromResolution(data, '2026-12-24', 'Europe/Istanbul').ranges.map((range) => [range.start, range.end]))
      .toEqual([['02:00:00', 'gün sonu']])
    expect(dayRangesFromResolution(data, '2026-12-25', 'Europe/Istanbul').ranges.map((range) => [range.start, range.end]))
      .toEqual([['00:00:00', '02:00:00']])
  })

  it('handles a 23-hour and a 25-hour day, and never calls a repeated hour a point', () => {
    const short = resolution([[{ earliestAt: '2026-03-08T05:00:00Z', latestAt: '2026-03-08T18:00:00Z' }]])
    expect(dayRangesFromResolution(short, '2026-03-08', 'America/New_York').ranges.map((range) => [range.start, range.end]))
      .toEqual([['00:00:00', '14:00:00']])
    const long = resolution([[{ earliestAt: '2026-11-01T04:00:00Z', latestAt: '2026-11-01T18:00:00Z' }]])
    expect(dayRangesFromResolution(long, '2026-11-01', 'America/New_York').ranges.map((range) => [range.start, range.end]))
      .toEqual([['00:00:00', '13:00:00']])
    const repeatedHour = resolution([[{ earliestAt: '2026-11-01T05:30:00Z', latestAt: '2026-11-01T06:30:00Z' }]])
    const repeated = dayRangesFromResolution(repeatedHour, '2026-11-01', 'America/New_York').ranges
    expect(repeated).toHaveLength(1)
    expect(repeated[0]!.kind).toBe('range')
    expect([repeated[0]!.start, repeated[0]!.end]).toEqual(['01:30:00', '01:30:00'])
  })

  it('reads split ranges from the API for a bulk-logged interval without exclusion arithmetic', () => {
    const data = resolution([[
      { earliestAt: '2026-12-23T21:00:00Z', latestAt: '2026-12-24T08:00:00Z' },
      { earliestAt: '2026-12-24T09:00:00Z', latestAt: '2026-12-24T10:35:00Z' },
    ]], [{ fromAt: '2026-12-24T08:00:00Z', toAt: '2026-12-24T09:00:00Z', reason: 'bulk-logged' }])
    const day = dayRangesFromResolution(data, '2026-12-24', 'Europe/Istanbul')
    expect(day.ranges.map((range) => [range.start, range.end])).toEqual([['00:00:00', '11:00:00'], ['12:00:00', '13:35:00']])
    expect(day.gaps.map((gap) => [gap.from, gap.to, gap.reason])).toEqual([['11:00:00', '12:00:00', 'bulk-logged']])
  })

  it('merges overlapping ranges of two paths into one line', () => {
    const data = resolution([
      [{ earliestAt: '2026-12-23T21:00:00Z', latestAt: '2026-12-24T08:00:00Z' }],
      [{ earliestAt: '2026-12-24T06:00:00Z', latestAt: '2026-12-24T10:35:00Z' }],
    ])
    expect(dayRangesFromResolution(data, '2026-12-24', 'Europe/Istanbul').ranges.map((range) => [range.start, range.end]))
      .toEqual([['00:00:00', '13:35:00']])
  })
  it('marks days only from API ranges', () => {
    const data = resolution([[{ earliestAt: '2026-12-23T21:00:00Z', latestAt: '2026-12-24T21:00:00Z' }]])
    expect([...markedDays(data, 'Europe/Istanbul')].sort()).toEqual(['2026-12-24'])
  })
})
