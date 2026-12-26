import { describe, expect, it, vi } from 'vitest'
import { fireEvent, screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { ChainMomentStep } from './chain-moment-step'
import { resolveLocalTime } from './chain-moment'
import type { RestorePointResolution } from './types'

const resolution: RestorePointResolution = {
  paths: [{
    chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1',
    kind: 'LogBacked', earliestAt: '2026-11-01T06:00:00Z', latestAt: '2026-11-01T18:30:00Z',
    latestIsConservative: false, memberCount: 3, brokenReason: null, members: [],
    points: [], excludedRanges: [{ fromAt: '2026-11-01T14:00:00Z', toAt: '2026-11-01T15:00:00Z', reason: 'bulk-logged' }],
    ranges: [
      { earliestAt: '2026-11-01T06:00:00Z', latestAt: '2026-11-01T14:00:00Z' },
      { earliestAt: '2026-11-01T15:00:00Z', latestAt: '2026-11-01T18:30:00Z' },
    ],
  }],
  target: null,
  restoreOnlyByDownload: false,
}
const props = {
  timeZone: 'America/New_York',
  resolution,
  targetResolution: null,
  latestAt: '2026-11-01T18:30:00Z',
  choice: 'specific' as const,
  day: '2026-11-01',
  time: '09:00:00',
  candidates: resolveLocalTime('2026-11-01', '09:00:00', 'America/New_York'),
  selectedCandidateUtc: null,
  pending: false,
  onChoice: vi.fn(),
  onDay: vi.fn(),
  onTime: vi.fn(),
  onCandidate: vi.fn(),
  onSelectInstant: vi.fn(),
  onBack: vi.fn(),
  onContinue: vi.fn(),
}

describe('chain moment step', () => {
  it('shows the schedule zone beside the time and plain-language ranges of the day', () => {
    render(<ChainMomentStep {...props} />)
    expect(screen.getByText('Saat dilimi: America/New_York · UTC-05:00')).toBeTruthy()
    expect(screen.getByText('01:00 ile 09:00 arası her an')).toBeTruthy()
    expect(screen.getByText('10:00 ile 13:30 arası her an')).toBeTruthy()
    expect(screen.getByText(/09:00 ile 10:00 arası geri yüklenemez/)).toBeTruthy()
    expect(screen.getByRole('button', { name: /geri yükleme noktası var/ })).toBeTruthy()
  })

  it('explains a refused time and offers the nearest moment before and after in one click', () => {
    const onSelectInstant = vi.fn()
    render(<ChainMomentStep {...props} time="09:30:00"
      candidates={resolveLocalTime('2026-11-01', '09:30:00', 'America/New_York')}
      targetResolution={{ outcome: 'Uncovered', requestedAt: '2026-11-01T14:30:00Z', effectiveAt: null, chainId: null, members: [],
        nearestBefore: { earliestAt: '2026-11-01T06:00:00Z', latestAt: '2026-11-01T14:00:00Z' },
        nearestAfter: { earliestAt: '2026-11-01T15:00:00Z', latestAt: '2026-11-01T18:30:00Z' }, reason: 'bulk-logged' }}
      onSelectInstant={onSelectInstant} />)
    expect(screen.getAllByText(/toplu veri yüklemesi/)).toHaveLength(2)
    const before = screen.getByRole('button', { name: /Önceki en yakın an/ })
    const after = screen.getByRole('button', { name: /Sonraki en yakın an/ })
    fireEvent.click(before)
    expect(onSelectInstant).toHaveBeenCalledWith('2026-11-01T14:00:00Z')
    fireEvent.click(after)
    expect(onSelectInstant).toHaveBeenCalledWith('2026-11-01T15:00:00Z')
    expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('names the gap between two ranges and shows a single moment instead of a range with equal ends', () => {
    render(<ChainMomentStep {...props} time="09:30:00"
      candidates={resolveLocalTime('2026-11-01', '09:30:00', 'America/New_York')}
      targetResolution={{ outcome: 'Uncovered', requestedAt: '2026-11-01T14:30:00Z', effectiveAt: null, chainId: null, members: [],
        nearestBefore: { earliestAt: '2026-11-01T14:00:00Z', latestAt: '2026-11-01T14:00:00Z' },
        nearestAfter: { earliestAt: '2026-11-01T15:00:00Z', latestAt: '2026-11-01T18:30:00Z' }, reason: 'between-coverage' }} />)
    expect(screen.getAllByText(/iki yedek aralığının arasında/).length).toBeGreaterThan(0)
    expect(screen.queryByText(/Önceki en yakın aralık/)).toBeNull()
    expect(screen.getByText(/Sonraki en yakın aralık/)).toBeTruthy()
    expect(screen.getByRole('button', { name: /Önceki en yakın an/ })).toBeTruthy()
  })

  it('shows both offsets of a repeated hour and preselects the earlier', async () => {
    const onContinue = vi.fn()
    const onCandidate = vi.fn()
    const candidates = resolveLocalTime('2026-11-01', '01:30:00', 'America/New_York')
    const targetResolution = { outcome: 'Covered' as const, requestedAt: '2026-11-01T05:30:00Z', effectiveAt: '2026-11-01T05:30:00Z', chainId: 'chain-1', members: [],
      nearestBefore: null, nearestAfter: null, reason: null }
    const { container } = render(<ChainMomentStep {...props} time="01:30:00" candidates={candidates}
      targetResolution={targetResolution} onCandidate={onCandidate} onContinue={onContinue} />)
    const earlier = screen.getByRole('radio', { name: '01:30:00 UTC-04:00' }) as HTMLInputElement
    const later = screen.getByRole('radio', { name: '01:30:00 UTC-05:00' }) as HTMLInputElement
    expect(earlier.checked).toBe(true)
    expect(later.checked).toBe(false)
    expect(within(screen.getByRole('status')).getByText(/Erken olan seçildi/)).toBeTruthy()
    fireEvent.click(later)
    expect(onCandidate).toHaveBeenCalledWith('2026-11-01T06:30:00.000Z')
    fireEvent.click(screen.getByRole('button', { name: 'Devam et →' }))
    expect(onContinue).toHaveBeenCalledTimes(1)
    expect(await axeViolations(container)).toEqual([])
  })
})

it('shows the approximate end for a last log without a valid restore time ending on a fraction', () => {
  const fractional: RestorePointResolution = {
    ...resolution,
    paths: [{ ...resolution.paths[0]!, latestIsConservative: true, latestAt: '2026-11-01T18:30:00.700Z',
      ranges: [{ earliestAt: '2026-11-01T06:00:00Z', latestAt: '2026-11-01T18:30:00Z' }] }],
  }
  render(<ChainMomentStep {...props} resolution={fractional} day="2026-11-01" time="09:00:00" />)
  expect(screen.getByText(/Aralığın sonu yaklaşıktır/)).toBeTruthy()
})

it('hides the refusal box when the time input is invalid', () => {
  render(<ChainMomentStep {...props} time="99:99:99" candidates={[]}
    targetResolution={{ outcome: 'Uncovered', requestedAt: '2026-11-01T14:30:00Z', effectiveAt: null, chainId: null, members: [],
      nearestBefore: { earliestAt: '2026-11-01T06:00:00Z', latestAt: '2026-11-01T14:00:00Z' },
      nearestAfter: null, reason: 'bulk-logged' }} />)
  expect(screen.queryByText('Seçilen an geri yüklenemez')).toBeNull()
  expect(screen.getByText('Saati saat:dakika:saniye olarak yazın, örneğin 14:30:00.')).toBeTruthy()
})

it('says when the displayed month has no restore points and disables Continue when day is cleared', () => {
  render(<ChainMomentStep {...props}
    resolution={{ paths: [], target: null, restoreOnlyByDownload: false }}
    day="" time="" candidates={[]} targetResolution={null} month="2026-10" monthLoading={false} />)
  expect(screen.getByText('Bu ayda geri yükleme noktası yok.')).toBeTruthy()
  expect(screen.queryByText('Saati SS:DD:SS biçiminde yazın.')).toBeNull()
  expect(screen.queryByText('Bu günün geri yüklenebilir aralıkları')).toBeNull()
  expect(screen.queryByText('Bu günde geri yükleme noktası yok.')).toBeNull()
  expect((screen.getByRole('button', { name: 'Devam et →' }) as HTMLButtonElement).disabled).toBe(true)
})
