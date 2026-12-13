import { describe, expect, it } from 'vitest'
import { backupFacts } from './backup-facts'
import type { BackupArtifact } from './types'

const artifact = (overrides: Partial<BackupArtifact>): BackupArtifact => ({
  id: 'artifact-1',
  state: 'Available',
  replicas: [],
  ...overrides,
} as BackupArtifact)

const replica = (verificationState: string, usable = true) => ({ id: `r-${verificationState}-${usable}`, verificationState, usable, status: 'Available' }) as BackupArtifact['replicas'][number]

describe('backupFacts', () => {
  it('shows integrity, verified copies and restore test as separate facts when measured', () => {
    const facts = backupFacts(artifact({ replicas: [replica('Verified'), replica('Verified')] }), 'Restored')
    expect(facts.integrity).toMatchObject({ level: 'safe' })
    expect(facts.verifiedCopies).toMatchObject({ count: 2 })
    expect(facts.restoreTest).toMatchObject({ level: 'safe' })
    expect(facts.backupResult.label).toBeTruthy()
  })

  it('never shows not measured integrity as safe or as a zero count of copies', () => {
    const facts = backupFacts(artifact({ replicas: [], replication: undefined }), undefined)
    expect(facts.integrity.level).not.toBe('safe')
    expect(facts.integrity.label).toBe('Ölçülmedi')
    expect(facts.verifiedCopies.count).toBeUndefined()
    expect(facts.restoreTest.label).toBe('Bilinmiyor')
  })

  it('does not count usable but unverified copies as verified', () => {
    const facts = backupFacts(artifact({ replicas: [replica('Pending', true), replica('Pending', true)] }), 'NotRun')
    expect(facts.verifiedCopies.count).toBe(0)
    expect(facts.integrity.level).toBe('running')
    expect(facts.restoreTest.label).toBe('Test edilmedi')
  })

  it('shows failed integrity separately from a successful backup result', () => {
    const facts = backupFacts(artifact({ state: 'Available', replicas: [replica('Failed', false)] }), 'Failed')
    expect(facts.backupResult.level).toBe('safe')
    expect(facts.integrity.level).toBe('urgent')
    expect(facts.restoreTest.level).toBe('urgent')
  })

  it('uses the required verified replica count when replication is measured', () => {
    const facts = backupFacts(artifact({
      replicas: [replica('Verified')],
      replication: { status: 'InsufficientReplicas', verifiedReplicas: 1, requiredVerifiedReplicas: 2, destinationCount: 2 } as BackupArtifact['replication'],
    }), undefined)
    expect(facts.verifiedCopies).toMatchObject({ count: 1, required: 2 })
    expect(facts.verifiedCopies.level).toBe('attention')
  })
})
