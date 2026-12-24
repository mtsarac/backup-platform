import { tx, useLanguage } from '@/lib/i18n'
import { useState, type ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useRemoveRollbackCopy, useRetryRestoreCleanup, useStartRestoreVerification } from './hooks'
import { isActiveRestore, verificationCheckLabel, verificationCleanupText } from './presentation'
import type { RestoreView } from './types'
import { formatDateTime } from '@/lib/format'
import { StatusBadge } from '@/components/ui/status-badge'
import { describeFailure } from '@/lib/api/failure-messages'
import { useIdempotencyKey } from '@/lib/idempotency-key'
import { restorePath } from '@/lib/routes'

export function RestoreStatusCard({ restore, progress, targetState, children }: { restore: RestoreView; progress: ReactNode; targetState?: ReactNode; children: ReactNode }) {
  useLanguage()
  const test = restore.purpose === 'Verification'
  const verification = test ? restore.result?.verification : undefined
  const checks = verification?.checks ?? []
  const settled = test && Boolean(restore.verificationOutcome || verification)
  return <Section card title={test ? tx("Restore testi sonucu") : tx("Geri yükleme özeti")} description={test && restore.verificationOutcome !== 'Failed' ? tx("Test geçici bir Database'e geri yükler; kullanıcının Database'i değiştirilmez.") : undefined}>
    <div className="space-y-3">
      {test && !settled && <p className="text-sm text-muted-foreground">{tx("Test henüz sonuçlanmadı.")}</p>}
      {test && restore.verificationOutcome === 'Failed' && (restore.reason || restore.failureCode) && <VerificationFailure restore={restore} />}
      <SettingRows>
        {(settled || checks.length > 0) && <SettingRow name={tx("Sonuç")} value={<div className="space-y-1">
          <span className="flex flex-wrap items-center gap-x-4 gap-y-1">
            {restore.verificationOutcome && <StatusBadge domain="verification" status={restore.verificationOutcome} />}
            {verification && <span>{tx("{0} okunabilir / {1} kullanıcı tablosu", { '0': verification.readableTableCount ?? '-', '1': verification.userTableCount ?? '-' })}</span>}
          </span>
          {checks.length > 0 && <ul aria-label={tx("Doğrulama kontrolleri")} className="flex flex-wrap gap-x-6 gap-y-1">{checks.map((check) => <li key={check.checkId} className="flex gap-2">
            <span className="min-w-0 break-words">{verificationCheckLabel(check.checkId)}</span><span className="font-medium">{check.status === 'Passed' ? tx('Geçti') : tx('Başarısız')}</span></li>)}</ul>}
        </div>} />}
        {test && <TemporaryDatabaseRow restore={restore} />}
        <RollbackCopyRow restore={restore} />
        {targetState}
        <SettingRow name={tx("İlerleme")} value={progress} />
        {children}
      </SettingRows>
    </div>
  </Section>
}

function TemporaryDatabaseRow({ restore }: { restore: RestoreView }) {
  useLanguage()
  const large = useLargeScreen()
  const retry = useRetryRestoreCleanup(restore.id)
  const cleanup = restore.cleanup
  if (!cleanup) return null
  return <SettingRow name={tx("Geçici Database")}
    value={<div className="space-y-1">
      <p>{verificationCleanupText(cleanup)}{cleanup.databaseName && <> · <code className="break-all font-mono">{cleanup.databaseName}</code></>}
      {cleanup.state === 'Pending' && !isActiveRestore(restore.status) && cleanup.nextAttemptAt && <span className="text-xs text-muted-foreground">{' '}{tx("Sonraki deneme:")}{' '}{formatDateTime(cleanup.nextAttemptAt)}</span>}</p>
      {cleanup.needsAttention && <Notice tone="warning">{tx("Otomatik denemeler tükendi. Geçici Database'in elle kaldırılması gerekebilir.")}</Notice>}
      {retry.error && <ErrorNotice error={retry.error} scope="restore" />}
    </div>}
    action={large && cleanup.state === 'Pending' && cleanup.canRequest && <Button variant="outline" size="sm" disabled={retry.isPending} onClick={() => retry.mutate('')}>{retry.isPending ? tx('İşleniyor…') : tx('Temizliği yeniden dene')}</Button>} />
}

function VerificationFailure({ restore }: { restore: RestoreView }) {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const navigate = useNavigate()
  const start = useStartRestoreVerification()
  const idempotencyKey = useIdempotencyKey()
  const failure = describeFailure(restore.failureCode, 'restore')
  const technical = [...failure.technical, ...(restore.reason ? [{ label: tx('Sunucu mesajı'), value: restore.reason }] : [])]
  async function retryTrusting() {
    const request = { agentId: restore.agentId, target: { ...restore.target, trustServerCertificate: true }, options: { verifyChecksum: true, verifyBackup: true } }
    try {
      const started = await start.mutateAsync({ artifactId: restore.artifactId, idempotencyKey: idempotencyKey.keyFor(request), request })
      idempotencyKey.settle()
      navigate(restorePath(tenantId, started.id))
    } catch (error) {
      idempotencyKey.settle(error)
    }
  }
  return <div className="space-y-3">
    <ErrorNotice {...failure} technical={technical} trust={large ? { note: tx("Bu güven yalnızca bu geri yükleme testi için geçerlidir; sertifika kaydedilmez."), pending: start.isPending, onConfirm: () => void retryTrusting() } : undefined} />
    {start.error && <ErrorNotice error={start.error} scope="restore" />}
  </div>
}

function RollbackCopyRow({ restore }: { restore: RestoreView }) {
  useLanguage()
  const large = useLargeScreen()
  const remove = useRemoveRollbackCopy(restore.id)
  const [open, setOpen] = useState(false)
  const cleanup = restore.cleanup
  if (cleanup?.kind !== 'RollbackCopy' || cleanup.state !== 'Retained') return null
  const name = cleanup.databaseName ?? ''
  async function confirm() {
    if (remove.isPending) return
    try { await remove.mutateAsync(name); setOpen(false) } catch {}
  }
  return <SettingRow name={tx("Rollback kopyası")}
    value={<>
      <p>{tx("Rollback kopyası saklanıyor:")}{' '}<code className="break-all font-mono">{name}</code>{tx(". Otomatik olarak asla kaldırılmaz.")}</p>
      {cleanup.retainedUntil && <p className="mt-1 text-muted-foreground">{tx("Koruma süresi sonu:")}{' '}{formatDateTime(cleanup.retainedUntil)}</p>}
      <ConfirmDialog destructive open={open && large} onClose={() => setOpen(false)} title={tx("Rollback kopyası kaldırılsın mı?")} confirmLabel={tx("Kalıcı olarak kaldır")} name={name}
        pending={remove.isPending} error={remove.error} errorScope="restore" onConfirm={() => void confirm()}
        consequence={{
          what: tx("Önceki veritabanı kalıcı olarak silinir."),
          who: tx("Geri yükleme öncesindeki veriye dönüş yolu kapanır."),
          reversible: tx("Hayır. Silinen veritabanı geri getirilemez."),
        }} />
    </>}
    action={large && cleanup.canRequest && <Button variant="destructive" size="sm" onClick={() => { remove.reset(); setOpen(true) }}>{tx("Rollback kopyasını kaldır")}</Button>} />
}
