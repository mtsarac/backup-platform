import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel } from '@/lib/status'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { StatusBadge } from '@/components/ui/status-badge'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { describeFailure } from '@/lib/api/failure-messages'
import { artifactState, deletionReason } from './format'
import { executionLocationLabel, storageProviderLabel } from '@/features/storage-connections/labels'
import type { BackupArtifact, BackupReplica } from './types'
import { ReplicationSummary } from '@/features/backups/replication'
import { ArtifactEncryptionSection } from '@/features/artifact-encryption/artifact-encryption-section'
import { formatBytes, formatDateTime } from '@/lib/format'

/** Metadata presentation also accepts the deliberately redacted platform support projection. */
export interface ArtifactPresentation extends Omit<BackupArtifact, 'attemptId' | 'replicas'> {
  replicas: (Pick<BackupReplica, 'id' | 'storageProvider' | 'sizeBytes' | 'checksum' | 'checksumAlgorithm' | 'verificationState' | 'verificationMethod' | 'createdAt' | 'verifiedAt' | 'status' | 'usable' | 'deleteRequestedAt' | 'deleteAfter' | 'deletedAt'> & Partial<BackupReplica> & { executionLocation?: string })[]
}

export function ArtifactDeletedNotice({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  if (artifact.state !== 'Deleted') return null
  return <Notice tone="info">{tx("Fiziksel dosyalar silindi. Bu yedek geri yüklenemez; kayıt yalnızca yedekleme geçmişidir.")}</Notice>
}

/** What this Backup is: the facts a reader needs first. */
export function ArtifactSummary({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  return <Section title={tx("Backup bilgileri")} description={tx("Bu dosyanın kaynağı, boyutu ve durumu.")}>
    <Facts columns={3}>
      <Fact label={tx("Durum")}><StatusBadge status={artifactState(artifact)} /></Fact>
      {artifact.replication && <Fact label={tx("Replikasyon")}><ReplicationSummary replication={artifact.replication} /></Fact>}
      <Fact label={tx("Backup tipi")}>{artifact.backupType ? statusLabel('backupType', artifact.backupType) : '\u2014'}</Fact>
      <Fact label={tx("Database")}>{artifact.databaseName || '—'}</Fact>
      <Fact label={tx("Backup Job")}>{artifact.jobName || '—'}</Fact>
      <Fact label={tx("Agent")}>{artifact.agentName || '—'}</Fact>
      <Fact label={tx("Boyut")}>{formatBytes(artifact.sizeBytes)}</Fact>
      <Fact label={tx("Oluşturulma")}>{formatDateTime(artifact.createdAt)}</Fact>
      <Fact label={tx("Kabul edilme")}>{formatDateTime(artifact.acceptedAt)}</Fact>
    </Facts>
  </Section>
}

export function ArtifactIntegrity({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  return <Section title={tx("Bütünlük")} description={tx("Kaynak ve kayıtlı dosyanın checksum değerleri.")}>
    <Facts columns={1}>
      <Fact label={tx("Checksum algoritması")}>{artifact.checksumAlgorithm}</Fact>
      <Fact label={tx("Kaynak checksum")}><code className="break-all font-mono text-sm">{artifact.sourceChecksum}</code></Fact>
      <Fact label={tx("Backup checksum")}><code className="break-all font-mono text-sm">{artifact.artifactChecksum}</code></Fact>
    </Facts>
  </Section>
}

export function ArtifactRetention({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  return <Section title={tx("Saklama ve silme")} description={tx("Dosyanın ne kadar saklanacağı ve silme sürecinin durumu.")}>
    <Facts>
      <Fact label={tx("Saklama süresi sonu")}>{artifact.retentionExpiresAt ? formatDateTime(artifact.retentionExpiresAt) : tx('Süre sınırı yok')}</Fact>
      <Fact label={tx("Otomatik silme koruması")}>{artifact.retentionPinnedAt ? tx("Etkin · {0}", { "0": formatDateTime(artifact.retentionPinnedAt) }) : tx('Yok')}</Fact>
      <Fact label={tx("Fiziksel silme en erken")}>{formatDateTime(artifact.deleteAfter)}</Fact>
      <Fact label={tx("Silme nedeni")}>{deletionReason(artifact.deleteReason)}</Fact>
    </Facts>
  </Section>
}

export function ArtifactMetadata({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  const meta = artifact.backupMetadata
  const isPg = meta?.engine === 'postgres'
  const isFiles = meta?.engine === 'file-system'
  return <Section title={isFiles ? tx('Dosya arşivi bilgileri') : isPg ? tx('PostgreSQL backup metadata') : tx('Database backup metadata')} description={isFiles ? tx('Dosya içeriği, izinler ve zaman damgaları SHA-256 manifestiyle korunur.') : isPg ? tx('pg_dump custom-format mantıksal Full Backup bilgileri.') : tx('Database motorunun bu backup için bildirdiği teknik bilgiler.')}>
    {meta ? <Facts columns={3}>
      <Fact label={tx("Engine")}>{meta.engine ? statusLabel('engine', meta.engine) : '\u2014'}</Fact>
      <Fact label={tx("Backup başladı")}>{formatDateTime(meta.backupStartedAt)}</Fact>
      <Fact label={tx("Backup tamamlandı")}>{formatDateTime(meta.backupFinishedAt)}</Fact>
      <Fact label={tx("Sunucu")}>{meta.instance?.serverName ?? '—'}</Fact>
      {!isPg && !isFiles && <Fact label={tx("SQL Server Instance")}>{meta.instance?.instanceName ?? '—'}</Fact>}
      <Fact label={tx("Sunucu sürümü")}>{meta.instance?.version ?? '—'}</Fact>
      {!isPg && !isFiles && <>
        <Fact label={tx("SQL Server edition")}>{meta.instance?.edition ?? '—'}</Fact>
        <Fact label={tx("SQL Server platform")}>{meta.instance?.hostPlatform ?? '—'}</Fact>
        <Fact label={tx("Recovery model")}>{meta.sqlDetails?.recoveryModel ?? '—'}</Fact>
        <Fact label={tx("Compatibility level")}>{meta.sqlDetails?.compatibilityLevel ?? '—'}</Fact>
        <Fact label={tx("User access")}>{meta.sqlDetails?.userAccess ?? '—'}</Fact>
        <Fact label={tx("Transparent data encryption")}>{meta.sqlDetails?.transparentDataEncryption ?? tx('Bildirilmedi')}</Fact>
      </>}
      {isPg && <>
        <Fact label={tx("Arşiv biçimi")}>{meta.postgreSqlDetails?.archiveFormat ?? 'custom'}{' '}{tx("· logical Full")}</Fact>
        <Fact label={tx("pg_dump sürümü")}>{meta.postgreSqlDetails?.clientVersion ?? '—'}</Fact>
        <Fact label={tx("Encoding")}>{meta.postgreSqlDetails?.encoding ?? '—'}</Fact>
        <Fact label={tx("Collation")}>{meta.postgreSqlDetails?.collation ?? '—'}</Fact>
        <Fact label={tx("Sunucu data_checksums")}>{meta.postgreSqlDetails?.dataChecksums ?? '—'}</Fact>
        <Fact label={tx("Kaynak Database boyutu (byte)")}>{meta.postgreSqlDetails?.databaseSizeBytes ?? '—'}</Fact>
        <Fact label={tx("Extensions")}>{meta.postgreSqlDetails?.extensions || '—'}</Fact>
      </>}
      <Fact label={tx("Backup doğrulaması")}>{meta.verification?.state ? statusLabel('general', meta.verification.state) : '\u2014'} · {meta.verification?.method ? statusLabel('verificationMethod', meta.verification.method) : '\u2014'}</Fact>
      <Fact label={tx("Doğrulama başladı")}>{formatDateTime(meta.verification?.startedAt)}</Fact>
      <Fact label={tx("Doğrulama tamamlandı")}>{formatDateTime(meta.verification?.finishedAt)}</Fact>
      {!isPg && !isFiles && <Fact label={tx("COPY_ONLY")}>{meta.appliedOptions?.copyOnly == null ? tx('Bildirilmedi') : meta.appliedOptions.copyOnly ? tx('Uygulandı') : tx('Uygulanmadı')}</Fact>}
      {([[isFiles ? tx('Bütünlük') : isPg ? 'data_checksums' : 'CHECKSUM', meta.appliedOptions?.checksum], [tx('Compression'), meta.appliedOptions?.compression]] as const).map(([label, applied]) => <Fact key={label} label={label}>{applied == null ? tx('Bildirilmedi') : applied ? tx('Uygulandı') : tx('Uygulanmadı')}</Fact>)}
    </Facts> : <p className="text-sm text-muted-foreground">{tx("Bu history kaydında Database backup metadata bulunmuyor.")}</p>}
  </Section>
}

type Replica = ArtifactPresentation['replicas'][number]

function ReplicaDetails({ replica }: { replica: Replica }) {
  return <Facts columns={1}>
    <Fact label={tx("Checksum")}><code className="break-all font-mono text-sm">{replica.checksum}</code></Fact>
    <Fact label={tx("Checksum algoritması")}>{replica.checksumAlgorithm}</Fact>
    <Fact label={tx("Silme yürütücüsü")}>{executionLocationLabel((replica.executionLocation ?? replica.deletionExecutor) === 'Agent' ? 'Agent' : 'Backend')}</Fact>
    <Fact label={tx("Silme istendi")}>{formatDateTime(replica.deleteRequestedAt)}</Fact>
    <Fact label={tx("Fiziksel silme en erken")}>{formatDateTime(replica.deleteAfter)}</Fact>
    {replica.deleteNextAttemptAt !== undefined && <Fact label={tx("Sonraki silme denemesi")}>{formatDateTime(replica.deleteNextAttemptAt)}</Fact>}
    {replica.deleteAttempts !== undefined && <Fact label={tx("Silme denemesi")}>{replica.deleteAttempts}</Fact>}
    {replica.deleteReason !== undefined && <Fact label={tx("Silme nedeni")}>{deletionReason(replica.deleteReason)}</Fact>}
  </Facts>
}

export function ArtifactReplicas({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  const columns: Column<Replica>[] = [
    { key: 'replica', header: tx("Replika"), card: 'title', wrap: true, render: replica => <>
      <span className="block font-medium">{tx("Replika")}{' '}{artifact.replicas.indexOf(replica) + 1} · {storageProviderLabel(replica.storageProvider)}</span>
      {replica.storageTarget !== undefined && <span className="block text-sm text-muted-foreground">{replica.storageTarget}</span>}
    </> },
    { key: 'status', header: tx("Durum"), card: 'status', wrap: true, render: replica => <div className="space-y-2">
      <StatusBadge status={replica.status} />
      {replica.waitingForAgent && <Notice tone="warning">{tx("Fiziksel silme için Agent bekleniyor. Agent yeniden bağlandığında silme işlemi devam edecek.")}</Notice>}
      {replica.status === 'Deleted' && <p className="text-sm text-muted-foreground">{tx("Fiziksel dosya kaldırıldı. Silinme:")}{' '}{formatDateTime(replica.deletedAt)}</p>}
      {replica.deleteFailureCode && !replica.waitingForAgent && <ErrorNotice title={tx("Silme tamamlanamadı")} {...describeFailure(replica.deleteFailureCode, 'delete')} dataImpact={tx("Bu kopya depolamada kalmış olabilir; diğer kopyalar etkilenmedi.")} action={replica.deleteNextAttemptAt ? tx("Depolama bağlantısını kontrol edin.") : undefined} />}
    </div> },
    { key: 'created', header: tx("Oluşturulma"), render: replica => formatDateTime(replica.createdAt) },
    { key: 'size', header: tx("Boyut"), render: replica => formatBytes(replica.sizeBytes) },
    { key: 'usable', header: tx("Kullanılabilir"), render: replica => replica.status === 'Deleted' ? tx('Hayır · geçmiş kaydı') : replica.usable ? tx('Evet · dosya korunuyor') : tx('Hayır') },
    { key: 'verification', header: tx("Doğrulama durumu"), render: replica => <StatusBadge status={replica.verificationState} /> },
    { key: 'method', header: tx("Doğrulama yöntemi"), render: replica => statusLabel('verificationMethod', replica.verificationMethod) },
    { key: 'verifiedAt', header: tx("Doğrulama zamanı"), render: replica => formatDateTime(replica.verifiedAt) },
    { key: 'details', header: tx("Checksum ve silme ayrıntıları"), wrap: true, render: replica => <ReplicaDetails replica={replica} /> },
  ]
  return <section aria-label={tx("Replikalar")} className="space-y-3">
    <h2 className="text-base font-semibold text-foreground">{tx("Replikalar")}{' '}<span className="font-normal text-muted-foreground">({artifact.replicas.length})</span></h2>
    <DataTable rows={artifact.replicas} columns={columns} keyExtractor={replica => replica.id} caption={tx("Replikalar")} emptyMessage={tx("Replika kaydı bulunamadı.")} />
  </section>
}

/** Everything about one Backup, stacked for the platform support view. */
export function ArtifactDetails({ artifact }: { artifact: ArtifactPresentation }) {
  useLanguage()
  return <div className="space-y-6">
    <ArtifactDeletedNotice artifact={artifact} />
    <ArtifactSummary artifact={artifact} />
    <ArtifactIntegrity artifact={artifact} />
    <ArtifactEncryptionSection encryption={artifact.encryption} />
    <ArtifactRetention artifact={artifact} />
    <ArtifactMetadata artifact={artifact} />
    <ArtifactReplicas artifact={artifact} />
  </div>
}
