import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ArtifactDeletedNotice } from '@/features/artifacts/artifact-details'
import { ArtifactAnswers } from '@/features/artifacts/artifact-answers'
import { ArtifactTechnical } from '@/features/artifacts/artifact-technical'
import { DeletionWarning } from '@/features/artifacts/deletion-warning'
import { ArtifactDownload } from '@/features/artifacts/artifact-download'
import { ArtifactSharesSection } from '@/features/artifacts/artifact-shares'
import { ArtifactVerificationSection } from '@/features/restores/verification'
import { artifactName, artifactState, canCancelDeletion, deletionInProgress } from '@/features/artifacts/format'
import { ReplicationSection } from '@/features/backups/replication'
import type { ReplicationDestination } from '@/features/artifacts/types'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { useArtifact, useArtifactActions, useReplicaRepair, useRepairStatus, useArtifactRepairs, useDeletionCheck, isUnseenWarning } from '@/features/artifacts/hooks'
import { useRestores } from '@/features/restores/hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAuth } from '@/features/auth/use-auth'
import { type ErrorDescription, describeError, describeFailure } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { linkClass } from '@/components/ui/form-styles'
import { storageProviderLabel } from '@/features/storage-connections/labels'
import { useLargeScreen } from '@/hooks/use-large-screen'

function DeleteCountdown({ deleteAfter }: { deleteAfter: string }) {
  useLanguage()
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(timer)
  }, [])
  const seconds = Math.max(0, Math.ceil((new Date(deleteAfter).getTime() - now) / 1000))
  const hours = Math.floor(seconds / 3600)
  const minutes = Math.floor((seconds % 3600) / 60)
  return <p className="text-sm text-foreground">{seconds > 0 ? tx("Fiziksel silmeye kalan süre: {0} sa {1} dk {2} sn", { "0": hours, "1": minutes, "2": seconds % 60 }) : tx('Bekleme süresi doldu. Fiziksel silme işleminin başlaması bekleniyor.')} <span>{tx("En erken:")}{' '}{formatDateTime(deleteAfter)}</span></p>
}

export function ArtifactDetail({ id, answers = true, verification = true, technical = true }: { id: string; answers?: boolean; verification?: boolean; technical?: boolean }) {
  useLanguage()
  const { tenantId } = useTenant()
  const { user } = useAuth()
  const large = useLargeScreen()
  const query = useArtifact(tenantId, id)
  const artifact = query.data
  const { requestDelete, cancelDelete, abandonDelete, retryDelete } = useArtifactActions(tenantId, id)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [abandonReplicaId, setAbandonReplicaId] = useState<string | null>(null)
  const [notice, setNotice] = useState('')
  const [showDownload, setShowDownload] = useState(false)
  const [showShares, setShowShares] = useState(false)
  const [activeRepairId, setActiveRepairId] = useState<string | null>(null)
  const [repairingDestId, setRepairingDestId] = useState<string | null>(null)
  const [repairError, setRepairError] = useState<ErrorDescription | null>(null)
  const [repairDestination, setRepairDestination] = useState<ReplicationDestination | null>(null)
  const [now, setNow] = useState(() => Date.now())
  const deletion = useDeletionCheck(tenantId, id, dialogOpen)
  const { startRepair, cancelRepair } = useReplicaRepair(tenantId, id)
  const repairQuery = useRepairStatus(tenantId, id, activeRepairId)
  const restoreTests = useRestores({ purpose: 'Verification', artifactId: id, pageSize: 10 }, Boolean(id))
  const latestRestoreTest = restoreTests.data?.items?.[0]
  const restoreTestOutcome = restoreTests.isPending || restoreTests.error ? undefined : latestRestoreTest ? latestRestoreTest.verificationOutcome ?? latestRestoreTest.status : null
  const repairsQuery = useArtifactRepairs(tenantId, id)

  const repairStatus = activeRepairId ? repairQuery.data?.status : undefined
  const repairFinished = repairStatus === 'Succeeded' || repairStatus === 'Failed' || repairStatus === 'Cancelled'
  const visibleNotice = repairStatus === 'Succeeded' ? tx('Replika başarıyla onarıldı ve doğrulandı.') : repairStatus === 'Cancelled' ? tx('Onarım işlemi iptal edildi.') : notice
  const visibleRepairError = repairError ?? (repairStatus === 'Failed' ? describeFailure(repairQuery.data?.failureCode) : null)
  const refetchArtifact = query.refetch
  useEffect(() => {
    if (repairStatus === 'Succeeded') void refetchArtifact()
  }, [repairStatus, refetchArtifact])

  const expiresAt = artifact?.retentionExpiresAt ? Date.parse(artifact.retentionExpiresAt) : null
  const pinnedAt = artifact?.retentionPinnedAt
  useEffect(() => {
    if (expiresAt === null || !Number.isFinite(expiresAt) || expiresAt <= now || pinnedAt) return
    const timer = window.setTimeout(() => setNow(Date.now()), Math.min(expiresAt - now, 2_147_483_647))
    return () => window.clearTimeout(timer)
  }, [expiresAt, now, pinnedAt])

  const canRepair = Boolean(
    isFeatureEnabled('replicaRepair') &&
    artifact &&
    artifact.state !== 'Deleted' &&
    (expiresAt === null || expiresAt > now || Boolean(pinnedAt)) &&
    artifact.replicas.some((r) => r.verificationState === 'Verified' && r.status === 'Available')
  )

  function handleRepair(dest: ReplicationDestination) {
    if (!canRepair || startRepair.isPending) return
    setActiveRepairId(null)
    setRepairError(null)
    setNotice('')
    const destKey = dest.storageConnectionId ?? dest.storageProvider
    setRepairingDestId(destKey)
    startRepair.mutate(
      { storageConnectionId: dest.storageConnectionId, storageProvider: dest.storageProvider },
      {
        onSuccess: (op) => {
          setRepairDestination(null)
          setActiveRepairId(op.id)
          setNotice(tx('Replika onarım işlemi başlatıldı.'))
        },
        onError: (err) => {
          setRepairingDestId(null)
          setRepairError(describeError(err))
        },
      }
    )
  }

  function handleCancelRepair() {
    if (!activeRepairId || cancelRepair.isPending) return
    cancelRepair.mutate(activeRepairId, {
      onSuccess: () => setNotice(tx('Onarım iptal isteği gönderildi.')),
      onError: (err) => setRepairError(describeError(err)),
    })
  }
  const busy = requestDelete.isPending || cancelDelete.isPending || abandonDelete.isPending || retryDelete.isPending
  const pending = artifact ? deletionInProgress(artifact) : false
  const cancellable = artifact ? canCancelDeletion(artifact) : false
  const mutationError = requestDelete.error || cancelDelete.error || abandonDelete.error || retryDelete.error

  function startDelete() {
    if (repairFinished) setActiveRepairId(null)
    setNotice('')
    requestDelete.mutate(deletion.check.data?.warning, {
      onSuccess: () => {
        setDialogOpen(false)
        setNotice(tx('Silme isteği alındı. Bekleme süresi başladı; fiziksel dosyalar hemen silinmez.'))
      },
      onError: deletion.showRefusedWarning,
    })
  }
  function cancelDeletion() {
    if (repairFinished) setActiveRepairId(null)
    setNotice('')
    cancelDelete.mutate(undefined, { onSuccess: () => setNotice(tx('Silme iptal edildi. Backup dosyaları korunuyor.')) })
  }
  const canRequestDelete = Boolean(artifact && artifact.state !== 'Deleted' && artifact.replicas.some((replica) => replica.status === 'Available'))
  const canDownload = Boolean(user?.role === 'UserAdmin' && artifact?.state === 'Available')
  return (
    <div className="space-y-6">
      <QueryState isPending={query.isPending} error={query.error}>
        {artifact && <>
          <ArtifactDeletedNotice artifact={artifact} />
          {artifactState(artifact) === 'DeleteFailed' && <p className="text-sm text-foreground">{tx('Fiziksel silme tamamlanamadı; dosyalar hâlâ depolamada olabilir.')}{' '}<Link className={linkClass} to={`/tenants/${tenantId}/storage`}>{tx('Depolama')}</Link></p>}
          {answers && <ArtifactAnswers artifact={artifact} now={now} restoreTestOutcome={restoreTestOutcome} />}
          {artifact.state !== 'Deleted' && (canDownload || large && (artifact.state === 'Available' || canRequestDelete)) && <Section card title={tx('Yedek dosyası işlemleri')}>
            <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
              <div role="group" aria-label={tx('Yedek dosyası işlemleri')} className="flex flex-wrap gap-2">
                {canDownload && <Button variant="outline" aria-expanded={showDownload} onClick={() => setShowDownload(shown => !shown)}>{tx('İndir')}</Button>}
                {large && artifact.state === 'Available' && <Button variant="outline" aria-expanded={showShares} onClick={() => setShowShares(shown => !shown)}>{tx('Paylaş')}</Button>}
              </div>
              {large && canRequestDelete && <div className="w-full border-t border-border pt-3 sm:ml-auto sm:w-auto sm:border-l sm:border-t-0 sm:pl-6 sm:pt-0">
                <Button variant="destructive" disabled={busy} onClick={() => { requestDelete.reset(); cancelDelete.reset(); setDialogOpen(true) }}>{tx('Sil')}</Button>
              </div>}
            </div>
          </Section>}
          {showDownload && canDownload && <ArtifactDownload tenantId={tenantId} artifactId={id} eligible={artifact.state === 'Available'} />}
          {(showShares || !large) && artifact.state === 'Available' && <ArtifactSharesSection tenantId={tenantId} artifact={artifact} readOnly={!large} />}
          {user?.role === 'PlatformAdmin' && <Notice tone="info">{tx('Platform yöneticileri doğrudan indirme yapamaz. İndirmek için bu yedek dosyasına ait etkin bir paylaşım gerekir.')}</Notice>}
          {pending && <Section card title={tx("Silme süreci")} className="border-warning-border">
            <div className="space-y-3">
              {artifact.deleteAfter && artifact.replicas.some(replica => replica.status === 'DeletePending') && <DeleteCountdown deleteAfter={artifact.deleteAfter} />}
              <p className="text-sm text-muted-foreground">{cancellable ? tx('Fiziksel silme henüz başlamadı. Yönetici silme isteğini iptal edebilir.') : tx('Silme isteği bu aşamada artık iptal edilemez.')}</p>
              {large && cancellable && <Button variant="outline" disabled={busy} onClick={cancelDeletion}>{cancelDelete.isPending ? tx('İptal ediliyor…') : tx('Silmeyi iptal et')}</Button>}
            </div>
          </Section>}
          {artifact.replicas.some(replica => replica.deleteFailureCode) && <Section card title={tx('Kopya silme sorunları')}>
            <div className="space-y-3">
              {artifact.replicas.filter(replica => replica.deleteFailureCode).map(replica => <div key={replica.id} className="space-y-2">
                <p className="text-sm text-foreground"><strong>{storageProviderLabel(replica.storageProvider)}</strong>{': '}{describeFailure(replica.deleteFailureCode, 'delete').what}</p>
                {replica.status === 'DeleteFailed' && replica.deleteNextAttemptAt === null && <p className="text-sm text-muted-foreground">{tx('Silme denemeleri durduruldu. Dosya depolamada kalabilir ve kota kullanmaya devam eder.')}</p>}
                {large && replica.status === 'DeleteFailed' && replica.deleteNextAttemptAt === null && replica.deleteAbandonedAt == null && replica.deletionExecutor === 'Backend' && <Button variant="outline" disabled={busy} onClick={() => retryDelete.mutate(replica.id, { onSuccess: () => setNotice(tx('Kopya için yeni bir silme denemesi planlandı.')) })}>{tx('Silmeyi yeniden dene')}</Button>}
                {large && (replica.waitingForAgent || replica.status === 'DeleteFailed' && replica.deleteAbandonedAt == null) && <Button variant="outline" disabled={busy} onClick={() => { abandonDelete.reset(); setAbandonReplicaId(replica.id) }}>{replica.deleteNextAttemptAt === null ? tx('Bu kopyanın sorununu kabul et') : tx('Bu kopya için silmeyi durdur')}</Button>}
              </div>)}
            </div>
          </Section>}
          {visibleNotice && <Notice tone="success">{visibleNotice}</Notice>}
          {mutationError && !dialogOpen && <ErrorNotice error={mutationError} />}
          {visibleRepairError && <ErrorNotice title={tx("Onarım başarısız")} {...visibleRepairError} />}
          {activeRepairId && repairQuery.data && !repairFinished && <Notice tone="info" title={tx("Onarım işlemi devam ediyor")}
            action={large ? <Button variant="outline" size="sm" disabled={cancelRepair.isPending} onClick={handleCancelRepair}>{cancelRepair.isPending ? tx('İptal ediliyor…') : tx('Onarımı iptal et')}</Button> : undefined}>{tx("Durum:")}{' '}{repairQuery.data.status === 'InProgress' ? tx('Aktarılıyor ve doğrulanıyor') : tx('Sırada')}
            {repairQuery.data.transferredBytes > 0 && tx(" · {0} MB aktarıldı", { "0": Math.round(repairQuery.data.transferredBytes / (1024 * 1024)) })}
          </Notice>}
          {verification && artifact.backupMetadata?.engine !== 'file-system' && <ArtifactVerificationSection tenantId={tenantId} artifact={artifact} readOnly={!large} />}
          {technical && <ArtifactTechnical artifact={artifact} replication={artifact.replication && <ReplicationSection replication={artifact.replication} onRepair={(destination) => { if (repairFinished) setActiveRepairId(null); setRepairError(null); setRepairDestination(destination) }} repairingDestinationId={repairFinished ? null : repairingDestId} canRepair={canRepair && large} repairs={repairsQuery.data} />} />}
        </>}
      </QueryState>
      <ConfirmDialog open={dialogOpen && canRequestDelete} onClose={() => { setDialogOpen(false); requestDelete.reset() }} title={tx("Yedek dosyası için silme isteği")} name={artifact ? artifactName(artifact) : ''}
        destructive
        consequence={{
          what: tx("Yedek dosyası hemen silinmez; bekleme süresi başlar. Süre dolunca kopyalar kalıcı olarak kaldırılır, geçmiş kaydı korunur. Kalan süre bu sayfada görünür."),
          who: tx("Bu dosyadan yapılacak indirmeler ve geri yüklemeler, bekleme süresi dolduktan sonra kullanılamaz."),
          reversible: tx("Evet, fiziksel silme başlamadan önce bu sayfadan “Silmeyi iptal et” ile vazgeçebilirsiniz. Süre dolunca silme geri alınamaz."),
        }}
        pending={requestDelete.isPending} error={isUnseenWarning(requestDelete.error) ? null : requestDelete.error}
        confirmLabel={tx("Bekleme süresini başlat")} confirmDisabled={!deletion.check.isSuccess || deletion.check.isFetching} onConfirm={startDelete}>
        {deletion.check.error && !deletion.check.isFetching && <ErrorNotice error={deletion.check.error} onRetry={() => void deletion.check.refetch()} />}
        <DeletionWarning checking={deletion.check.isFetching} check={deletion.check.data} refused={isUnseenWarning(requestDelete.error)} />
      </ConfirmDialog>
      <ConfirmDialog destructive open={abandonReplicaId !== null} onClose={() => setAbandonReplicaId(null)} title={tx('Kopya silme denemeleri durdurulsun mu?')}
        consequence={{
          what: tx('Bu kopya için otomatik silme denemeleri durur. Dosyanın silindiği doğrulanmaz.'),
          who: tx('Kopya kaydı, depolama bağlantısı ve kota kullanımı korunur.'),
          reversible: tx('Bu işlem silinmiş olabilecek dosyaları geri getirmez.'),
        }}
        pending={abandonDelete.isPending} error={abandonDelete.error} confirmLabel={tx('Denemeleri durdur')} onConfirm={() => {
          if (abandonReplicaId) abandonDelete.mutate(abandonReplicaId, { onSuccess: () => { setAbandonReplicaId(null); setNotice(tx('Kopya için silme denemeleri durduruldu.')) } })
        }} />
      <ConfirmDialog destructive={false} open={Boolean(repairDestination) && canRepair} onClose={() => setRepairDestination(null)} title={tx("Replika onarılsın mı?")}
        consequence={{
          what: <>{tx("Doğrulanmış bir kopyadan")}{' '}<strong>{repairDestination ? storageProviderLabel(repairDestination.storageProvider) : ''}</strong>{' '}{tx("hedefine yeni bir kopya aktarılır ve sağlama toplamı doğrulanır.")}</>,
          who: tx("Depolama alanı ve aktarım kotası kullanılır. Kaynak kopya korunur."),
          reversible: tx("Evet. Onarım sürerken iptal edebilirsiniz; kaynak kopyanız değişmez."),
        }}
        pending={startRepair.isPending} error={visibleRepairError} confirmLabel={tx("Onarımı başlat")} onConfirm={() => { if (repairDestination) handleRepair(repairDestination) }} />
    </div>
  )
}
