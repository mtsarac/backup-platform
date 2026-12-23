import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ArtifactDeletedNotice } from './artifact-details'
import { DeletionWarning } from './deletion-warning'
import { ArtifactDownload } from './artifact-download'
import { ArtifactSharesSection } from './artifact-shares'
import { artifactName, artifactState, canCancelDeletion, deletionInProgress } from './format'
import { useArtifact, useArtifactActions, useDeletionCheck, isUnseenWarning } from './hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAuth } from '@/features/auth/use-auth'
import { describeFailure } from '@/lib/api/failure-messages'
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

export function ArtifactActions({ id }: { id: string }) {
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
  const deletion = useDeletionCheck(tenantId, id, dialogOpen)
  const busy = requestDelete.isPending || cancelDelete.isPending || abandonDelete.isPending || retryDelete.isPending
  const pending = artifact ? deletionInProgress(artifact) : false
  const cancellable = artifact ? canCancelDeletion(artifact) : false
  const mutationError = requestDelete.error || cancelDelete.error || abandonDelete.error || retryDelete.error

  function startDelete() {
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
          {notice && <Notice tone="success">{notice}</Notice>}
          {mutationError && !dialogOpen && <ErrorNotice error={mutationError} />}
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
    </div>
  )
}
