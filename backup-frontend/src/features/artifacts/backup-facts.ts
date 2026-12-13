import { tx } from '@/lib/i18n'
import { statusLabel, type StatusLevel } from '@/lib/status'
import { artifactState } from './format'
import type { BackupArtifact } from './types'

export interface BackupFact {
  level: StatusLevel
  label: string
  text: string | null
}

export interface VerifiedCopiesFact extends BackupFact {
  count: number | undefined
  required: number | undefined
}

export interface BackupFacts {
  backupResult: BackupFact
  integrity: BackupFact
  verifiedCopies: VerifiedCopiesFact
  restoreTest: BackupFact
}

export function backupFacts(artifact: BackupArtifact, restoreTestOutcome?: string | null): BackupFacts {
  const state = artifactState(artifact)
  const backupResult: BackupFact = {
    level: state === 'Available' ? 'safe' : state === 'Unverified' ? 'attention' : state === 'DeleteFailed' ? 'urgent' : 'neutral',
    label: statusLabel('general', state),
    text: null,
  }

  const verified = artifact.replicas.filter(replica => replica.verificationState === 'Verified' && replica.usable)
  const failed = artifact.replicas.some(replica => replica.verificationState === 'Failed')
  const pending = artifact.replicas.some(replica => replica.verificationState === 'Pending')
  const integrity: BackupFact = verified.length > 0
    ? { level: 'safe', label: tx('Sağlam'), text: verified.length === 1 ? tx('Kopyanın bütünlüğü doğrulandı.') : tx('{0} kopyanın bütünlüğü doğrulandı.', { '0': verified.length }) }
    : failed
      ? { level: 'urgent', label: tx('Bütünlük sağlanamadı'), text: tx('Bütünlüğü doğrulanmış bir kopya yok. Bu dosyaya güvenmeyin; yeni bir yedek almayı düşünün.') }
      : pending
        ? { level: 'running', label: tx('Doğrulanıyor'), text: tx('Kopyanın bütünlüğü henüz doğrulanıyor.') }
        : { level: 'neutral', label: tx('Ölçülmedi'), text: tx('Bu kopyanın bütünlüğü henüz ölçülmedi.') }

  const replication = artifact.replication
  const measuredCount = replication ? replication.verifiedReplicas : artifact.replicas.length > 0 ? verified.length : undefined
  const required = replication?.requiredVerifiedReplicas
  const verifiedCopies: VerifiedCopiesFact = measuredCount === undefined
    ? { level: 'neutral', label: tx('Bilinmiyor'), text: tx('Doğrulanmış kopya sayısı bilinmiyor.'), count: undefined, required }
    : required === undefined
      ? { level: 'neutral', label: tx('{0} doğrulanmış kopya', { '0': measuredCount }), text: null, count: measuredCount, required }
      : measuredCount >= required
        ? { level: 'safe', label: tx('{0} / {1} doğrulanmış kopya', { '0': measuredCount, '1': required }), text: null, count: measuredCount, required }
        : { level: 'attention', label: tx('{0} / {1} doğrulanmış kopya', { '0': measuredCount, '1': required }), text: tx('Gerekli doğrulanmış kopya sayısına ulaşılmadı.'), count: measuredCount, required }

  const restoreTest: BackupFact = restoreTestOutcome === undefined
    ? { level: 'neutral', label: tx('Bilinmiyor'), text: tx('Geri yükleme testi sonucu bilinmiyor.') }
    : restoreTestOutcome === null || restoreTestOutcome === 'NotRun'
      ? { level: 'neutral', label: tx('Test edilmedi'), text: tx('Bu yedek için geri yükleme testi yapılmadı.') }
      : { level: restoreTestOutcome === 'Restored' ? 'safe' : restoreTestOutcome === 'Failed' ? 'urgent' : restoreTestOutcome === 'Running' ? 'running' : 'neutral', label: statusLabel('verification', restoreTestOutcome), text: null }

  return { backupResult, integrity, verifiedCopies, restoreTest }
}
