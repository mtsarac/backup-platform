import { tx, useLanguage } from '@/lib/i18n'
import { StatusBadge } from '@/components/ui/status-badge'
import { Section, Fact, Facts } from '@/components/ui/section'
import { formatDateTime } from '@/lib/format'
import { deletionInProgress } from './format'
import { backupFacts, type BackupFact } from './backup-facts'
import type { BackupArtifact } from './types'

function deletion(artifact: BackupArtifact, now: number): BackupFact {
  if (artifact.retentionPinnedAt) return { level: 'safe', label: tx('Korumalı'), text: tx('Otomatik silme koruması etkin; saklama süresi dolsa bile şimdilik silinmez.') }
  if (artifact.retentionExpiresAt) {
    return Date.parse(artifact.retentionExpiresAt) <= now
      ? { level: 'attention', label: tx('Süresi doldu'), text: tx('Saklama süresi doldu; silme işlemi yakında başlar.') }
      : { level: 'safe', label: tx('Saklanıyor'), text: tx('Saklama süresi dolunca silinir: {0}.', { '0': formatDateTime(artifact.retentionExpiresAt) }) }
  }
  return { level: 'neutral', label: tx('Süre sınırı yok'), text: tx('Siz silme isteği oluşturmadıkça saklanır.') }
}

export function ArtifactAnswers({ artifact, now, restoreTestOutcome }: { artifact: BackupArtifact; now: number; restoreTestOutcome?: string | null }) {
  useLanguage()
  if (artifact.state === 'Deleted') return null
  const facts = backupFacts(artifact, restoreTestOutcome)
  const answers: [string, BackupFact][] = [
    [tx('Yedek sonucu'), facts.backupResult],
    [tx('Bütünlük'), facts.integrity],
    [tx('Doğrulanmış kopyalar'), facts.verifiedCopies],
    [tx('Geri yükleme testi'), facts.restoreTest],
  ]
  if (!deletionInProgress(artifact) && artifact.state !== 'DeletePending') answers.push([tx('Saklama ve silme'), deletion(artifact, now)])
  return <Section card title={tx('Kısaca durum')}>
    <Facts columns={3}>
      {answers.map(([question, { level, label, text }]) => <Fact key={question} label={question}><span className="block space-y-1.5"><StatusBadge level={level}>{label}</StatusBadge>{text && <span className="block text-sm text-foreground">{text}</span>}</span></Fact>)}
    </Facts>
  </Section>
}
