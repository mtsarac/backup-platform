import { describe, expect, it, vi } from 'vitest'
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
import { MemoryRouter } from 'react-router-dom'
import { render, screen } from '@/test/render'
import { ChainCard, activeChainPath, chainCountsByType, chainRanges } from './chain-card'
import { savedJob } from './test-fixtures'
import type { BackupJob } from './types'
import type { components } from '@/lib/api/generated'
import { formatDateTime } from '@/lib/format'

type Resolution = components['schemas']['RestorePointResolution']
const member = (artifactId: string, backupType: string, at: string) => ({ artifactId, backupType, ordinal: 1, at, firstLsn: 1, lastLsn: 1, lastValidRestoreTime: null, hasBulkLoggedData: false })
const jobWith = (patch: Partial<BackupJob>): BackupJob => ({ ...savedJob, ...patch })
const window = (patch: Partial<components['schemas']['RestorePointWindowView']> = {}): components['schemas']['RestorePointWindowView'] => ({
  earliestAt: '2026-10-01T02:00:00Z', latestAt: '2026-10-03T02:00:00Z', latestIsConservative: false, pathCount: 2, brokenReason: null, exceedsKeepFor: false, ...patch,
})
const path = (anchorArtifactId: string, excludedRanges: { fromAt: string; toAt: string; reason: string }[] = [], members = [
  member('anchor-1', 'Full', '2026-10-01T02:00:00Z'),
  member('d1', 'Differential', '2026-10-01T03:00:00Z'),
  member('d2', 'Differential', '2026-10-02T03:00:00Z'),
  member('d3', 'Differential', '2026-10-03T01:00:00Z'),
  member('l1', 'TransactionLog', '2026-10-01T04:00:00Z'),
  member('l2', 'TransactionLog', '2026-10-02T04:00:00Z'),
]) => ({
  chainId: 'chain-1', anchorArtifactId, databaseName: 'ERP', databaseFamilyId: 'family', kind: 'LogBacked' as const,
  earliestAt: '2026-10-01T02:00:00Z', latestAt: '2026-10-03T02:00:00Z', latestIsConservative: false,
  memberCount: members.length, brokenReason: null, members, points: [], excludedRanges, ranges: [],
})
const resolution: Resolution = { paths: [path('artifact-old', [], [member('artifact-old', 'Full', '2026-09-01T02:00:00Z')]), path('artifact-new')], target: null, restoreOnlyByDownload: false }

describe('chain card', () => {
  it('counts members from the active chain path only and shows the resolver ranges, not holes', () => {
    const job = jobWith({
      chain: { id: 'chain-1', admissionState: 'Active', anchorArtifactId: 'artifact-new', databaseName: 'ERP', databaseFamilyId: 'family', createdAt: '2026-10-01T02:00:00Z', closedAt: null, lastMemberAt: '2026-10-03T02:00:00Z', brokenReason: null },
      restorableWindow: window(),
    })
    const withGap = { ...resolution, paths: [resolution.paths[0]!, path('artifact-new', [{ fromAt: '2026-10-02T05:00:00Z', toAt: '2026-10-02T07:00:00Z', reason: 'bulk-logged' }])] }
    expect(chainCountsByType(job, withGap)).toEqual([
      { type: 'Full', count: 1 }, { type: 'Differential', count: 3 }, { type: 'TransactionLog', count: 2 },
    ])
    expect(chainRanges(activeChainPath(job, withGap))).toEqual([
      { earliestAt: '2026-10-01T02:00:00Z', latestAt: '2026-10-02T05:00:00Z' },
      { earliestAt: '2026-10-02T07:00:00Z', latestAt: '2026-10-03T02:00:00Z' },
    ])
    render(<MemoryRouter><ChainCard job={job} resolution={withGap} /></MemoryRouter>)
    expect(screen.getByText('Kesintisiz')).toBeInTheDocument()
    expect(screen.getByText(/2 ayrı aralık/)).toBeInTheDocument()
    expect(screen.getByText(/Tam yedek: 1 · Fark yedeği: 3 · İşlem günlüğü yedeği: 2/)).toBeInTheDocument()
    expect(screen.queryByText(/yol/)).not.toBeInTheDocument()
  })
  it('shows one moment when the range has a single point', () => {
    const moment = '2026-10-01T02:00:00Z'
    const single = { ...path('artifact-new', [], [member('artifact-new', 'Full', moment)]), earliestAt: moment, latestAt: moment }
    const job = jobWith({
      chain: { id: 'chain-1', admissionState: 'Active', anchorArtifactId: 'artifact-new', databaseName: 'ERP', databaseFamilyId: 'family', createdAt: moment, closedAt: null, lastMemberAt: moment, brokenReason: null },
      restorableWindow: window({ earliestAt: moment, latestAt: moment }),
    })
    render(<MemoryRouter><ChainCard job={job} resolution={{ paths: [single], target: null, restoreOnlyByDownload: false }} /></MemoryRouter>)
    const range = screen.getByText('Geri yüklenebilir aralık').parentElement as HTMLElement
    expect(range).toHaveTextContent(formatDateTime(moment))
    expect(range).not.toHaveTextContent(' – ')
  })

  it('does not fall back to another chain when the anchor is missing', () => {
    const job = jobWith({
      chain: { id: 'chain-1', admissionState: 'Active', anchorArtifactId: 'missing-anchor', databaseName: 'ERP', databaseFamilyId: 'family', createdAt: '2026-10-01T02:00:00Z', closedAt: null, lastMemberAt: '2026-10-03T02:00:00Z', brokenReason: null },
      restorableWindow: window(),
    })
    expect(activeChainPath(job, resolution)).toBeUndefined()
    expect(chainCountsByType(job, resolution)).toBeNull()
    expect(chainRanges(activeChainPath(job, resolution))).toEqual([])
    render(<MemoryRouter><ChainCard job={job} resolution={resolution} /></MemoryRouter>)
    expect(screen.getAllByText('-').length).toBeGreaterThan(0)
    expect(screen.queryByText(/Tam yedek: /)).not.toBeInTheDocument()
  })

  it('maps a broken reason to plain language and tells the customer to take a new full backup', () => {
    const job = jobWith({
      chain: { id: 'chain-1', admissionState: 'Broken', anchorArtifactId: 'artifact-new', databaseName: 'ERP', databaseFamilyId: 'family', createdAt: '2026-10-01T02:00:00Z', closedAt: null, lastMemberAt: '2026-10-03T02:00:00Z', brokenReason: 'log-coverage' },
      restorableWindow: window({ brokenReason: 'log-coverage' }),
    })
    render(<MemoryRouter><ChainCard job={job} resolution={resolution} /></MemoryRouter>)
    expect(screen.getByText('Koptu')).toBeInTheDocument()
    expect(screen.getByText(/İşlem günlüğü yedeklerinde bir boşluk var/)).toBeInTheDocument()
    expect(screen.getByText(/Zinciri yeniden kurmak için yeni bir tam yedek alın/)).toBeInTheDocument()
    expect(screen.queryByText('log-coverage')).not.toBeInTheDocument()
  })

  it('explains why differential and log schedules are paused without a full backup and names copy-only', () => {
    const job = jobWith({
      chain: null,
      restorableWindow: null,
      configuration: { ...savedJob.configuration, copyOnly: true },
      plan: { entries: [
        savedJob.plan!.entries[0]!,
        { backupType: 'Differential', schedule: { enabled: true, cronExpression: '0 */6 * * *', timeZone: 'UTC', missedRunGraceSeconds: 1800, effectiveFrom: '2026-10-01T00:00:00Z', nextOccurrenceAt: null } },
      ] },
    })
    render(<MemoryRouter><ChainCard job={job} /></MemoryRouter>)
    expect(screen.getByText('Henüz tam yedek yok')).toBeInTheDocument()
    expect(screen.getByText('Bağımsız kopya')).toBeInTheDocument()
    expect(screen.getByText(/Tam yedek olmadan fark ve işlem günlüğü zamanlamaları çalışmaz/)).toBeInTheDocument()
  })
})
