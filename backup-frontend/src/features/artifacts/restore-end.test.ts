import { describe, expect, it } from 'vitest'
import { artifactRestoreEndAt } from './restore-end'
import type { RestorePointResolution } from '@/features/restores/types'
import type { BackupArtifact } from './types'

const base: BackupArtifact = {
  id: 'artifact-1', backupType: 'TransactionLog', databaseName: 'SalesDB', state: 'Available',
  sizeBytes: 1000, sourceChecksum: 'sha256-test', artifactChecksum: 'sha256-test', checksumAlgorithm: 'sha256',
  createdAt: '2026-12-24T11:00:00Z', acceptedAt: '2026-12-24T11:00:00Z',
  retentionExpiresAt: null, retentionPinnedAt: null, deleteAfter: null, deleteReason: null,
  cancelDeleteAllowed: true, replicas: [],
}

function member(at: string, lastValidRestoreTime: string | null = null): RestorePointResolution['paths'][number]['members'][number] {
  return { artifactId: 'artifact-1', backupType: 'TransactionLog', ordinal: 2, at, firstLsn: 10, lastLsn: 20,
    lastValidRestoreTime, hasBulkLoggedData: false }
}

describe('backup end used by the resolver', () => {
  it('uses the member proven end when platform createdAt differs from it', () => {
    const resolution: RestorePointResolution = {
      paths: [{ chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1',
        kind: 'LogBacked', earliestAt: '2026-12-24T05:00:00Z', latestAt: '2026-12-24T10:35:00Z',
        latestIsConservative: false, memberCount: 2, brokenReason: null, members: [member('2026-12-24T10:40:00Z', '2026-12-24T10:35:00Z')],
        points: [], excludedRanges: [], ranges: [{ earliestAt: '2026-12-24T05:00:00Z', latestAt: '2026-12-24T10:35:00Z' }] }],
      target: null, restoreOnlyByDownload: false,
    }
    expect(artifactRestoreEndAt(base, resolution)).toBe('2026-12-24T10:35:00Z')
  })

  it('uses the discrete point time for a full or differential backup', () => {
    const resolution: RestorePointResolution = {
      paths: [{ chainId: 'chain-1', anchorArtifactId: 'anchor-1', databaseName: 'SalesDB', databaseFamilyId: 'family-1',
        kind: 'DataOnly', earliestAt: '2026-12-24T05:00:00Z', latestAt: '2026-12-24T08:00:00Z',
        latestIsConservative: false, memberCount: 2, brokenReason: null, members: [],
        points: [{ artifactId: 'artifact-1', backupType: 'Full', at: '2026-12-24T05:00:00Z' }],
        excludedRanges: [], ranges: [{ earliestAt: '2026-12-24T05:00:00Z', latestAt: '2026-12-24T05:00:00Z' }] }],
      target: null, restoreOnlyByDownload: false,
    }
    expect(artifactRestoreEndAt(base, resolution)).toBe('2026-12-24T05:00:00Z')
  })
})
