import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { RefreshCw, RotateCcw } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { accountingModeLabels, enforcementModeLabels, scopeLabels } from '@/features/storage/labels'
import { StandingBadge } from '@/features/storage/quota-summary'
import { QuotaMeter } from '@/features/storage/quota-meter'
import { formatBytes, formatDateTime } from '@/lib/format'
import { usePlatformTenantQuota, useRebuildUsage, useReconcileUsage } from './hooks'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { useTenantDeletion } from '../hooks'
import { StoppedDeletionsSetting } from '../tenant-deletion'
import { WorkspaceStorageFacts } from './workspace-storage-section'

export function TenantStorageSection({ tenantId, tenantName, editable: allowed = true }: { tenantId: string; tenantName: string; editable?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const editable = allowed && large
  const deletion = useTenantDeletion(tenantId)
  const query = usePlatformTenantQuota(tenantId)
  const reconcile = useReconcileUsage(tenantId)
  const rebuild = useRebuildUsage(tenantId)
  const [confirmOp, setConfirmOp] = useState<'reconcile' | 'rebuild' | null>(null)
  const [lastResult, setLastResult] = useState<string | null>(null)

  const quota = query.data

  function runReconcile() {
    setLastResult(null)
    reconcile.mutate(undefined, {
      onSuccess: (res) => {
        setConfirmOp(null)
        setLastResult(
          res.drifted
            ? tx("Reconcile tamamlandı: sapma düzeltildi ({0} rezerve temizlendi).", { "0": res.reservationsReleased })
            : tx('Reconcile tamamlandı: sapma tespit edilmedi.'),
        )
      },
    })
  }

  function runRebuild() {
    setLastResult(null)
    rebuild.mutate(undefined, {
      onSuccess: (res) => {
        setConfirmOp(null)
        setLastResult(
          tx("Rebuild tamamlandı: kullanım yeniden hesaplandı (V{0}, {1} rezerve temizlendi).", { "0": res.policyVersion, "1": res.reservationsReleased }),
        )
      },
    })
  }

  return (
    <Section title={<span className="inline-flex flex-wrap items-center gap-2">{tx("Depolama ve Kota")}{' '}{quota && <StandingBadge quota={quota} />}</span>} actions={<>
          <Button
            variant="outline"
            size="sm"
            disabled={query.isFetching}
            onClick={() => void query.refetch()}
            title={tx("Kullanım verisini yenile")}
          >
            <RefreshCw className={`size-3.5 ${query.isFetching ? 'animate-spin' : ''}`} />{tx("Yenile")}</Button>
          {editable && <><Button variant="outline" size="sm" onClick={() => { reconcile.reset(); setConfirmOp('reconcile') }}>{tx("Kullanımı doğrula")}</Button>
          <Button variant="outline" size="sm" onClick={() => { rebuild.reset(); setConfirmOp('rebuild') }}><RotateCcw className="size-3.5" />{tx("Baştan hesapla")}</Button></>}
      </>}>
      <div className="space-y-4">
      {lastResult && <Notice tone="success">{lastResult}</Notice>}
      {deletion.data && deletion.data.stopped > 0 && <StoppedDeletionsSetting tenantId={tenantId} status={deletion.data} editable={editable} />}

      <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
        {quota && (
          <div className="space-y-4">
            <SettingRows>
              <SettingRow name={tx("Kullanım")} value={<div className="space-y-1">
                <p><span className="font-semibold">{formatBytes(quota.usedBytes + quota.reservedBytes)}</span>{' '}{tx("(kullanılan {0}, ayrılmış {1})", { "0": formatBytes(quota.usedBytes), "1": formatBytes(quota.reservedBytes) })}</p>
                {quota.limitBytes !== null && <QuotaMeter usedBytes={quota.usedBytes} reservedBytes={quota.reservedBytes} limitBytes={quota.limitBytes} state={quota.state} />}
              </div>} />
              <SettingRow name={tx("Etkin limit")} value={quota.limitBytes === null
                ? (quota.subscriptionStatus === 'NoSubscription' ? tx('Tanımlı değil (abonelik yok)') : tx('Limitsiz'))
                : formatBytes(quota.limitBytes)} />
              {quota.remainingBytes !== null && <SettingRow name={tx("Kalan")} value={formatBytes(quota.remainingBytes)} />}
            </SettingRows>


            {!quota.newBackupsAllowed && <ErrorNotice what={tx("Yeni yedekleme başlatma engellendi.")} action={tx("Kota ve abonelik durumunu gözden geçirin.")} technical={[{ label: tx("Red kodu"), value: quota.denialCode ?? tx("bilinmiyor") }]} />}

          </div>
        )}
      </QueryState>

      <WorkspaceStorageFacts tenantId={tenantId} tenantName={tenantName} editable={editable} technical={[
        { label: tx("Çalışma alanı kimliği"), value: tenantId },
        ...(quota ? [
          { label: tx("Son hesaplama"), value: formatDateTime(quota.calculatedAt, tx('Henüz bildirilmedi')) },
          { label: tx("Politika kimliği"), value: quota.policy.policyId },
          { label: tx("Politika anahtarı"), value: quota.policy.key },
          { label: tx("Politika sürümü"), value: String(quota.policy.version) },
          { label: tx("Hesaplama modu"), value: accountingModeLabels[quota.accountingMode] },
          { label: tx("Uygulama modu"), value: enforcementModeLabels[quota.enforcementMode] },
          { label: tx("Kapsam"), value: scopeLabels(quota.includedStorageScopes).join('; ') },
        ] : []),
      ]} />

      <ConfirmDialog destructive={false}
        open={confirmOp === 'reconcile'}
        onClose={() => setConfirmOp(null)}
        title={tx("Depolama kullanımı doğrulansın mı (Reconcile)?")}
        consequence={{
          what: tx("“{0}” çalışma alanının aktif yedek dosyaları ve kopyaları taranarak izlenen kullanım ile eşitlenir; süresi dolan rezervasyonlar serbest bırakılır.", { "0": tenantName }),
          who: tx("Yalnızca bu çalışma alanının kota hesabı etkilenir; yedekler değişmez."),
          reversible: tx("Evet. İşlem yalnızca sayıları günceller; istediğiniz zaman yeniden çalıştırabilirsiniz."),
        }}
        confirmLabel={tx("Doğrulamayı çalıştır")}
        pending={reconcile.isPending}
        error={reconcile.error}
        onConfirm={runReconcile}
      />

      <ConfirmDialog destructive={false}
        open={confirmOp === 'rebuild'}
        name={tenantName}
        onClose={() => setConfirmOp(null)}
        title={tx("Depolama kullanımı sıfırdan hesaplansın mı (Rebuild)?")}
        consequence={{
          what: tx("“{0}” çalışma alanının kullanım tablosu sıfırlanır; tüm yedek dosyaları ve kopyaları geçerli kota politikası ({1}) kurallarına göre baştan hesaplanır. İşlem denetim kaydı oluşturur.", { "0": tenantName, "1": quota?.policy.key ?? tx('varsayılan') }),
          who: tx("Yalnızca bu çalışma alanının kota hesabı etkilenir; yedekler değişmez. Hesap sürerken kullanım rakamları geçici olarak değişebilir."),
          reversible: tx("Evet. Hesabı istediğiniz zaman yeniden çalıştırabilirsiniz."),
        }}
        confirmLabel={tx("Sıfırdan hesapla")}
        pending={rebuild.isPending}
        error={rebuild.error}
        onConfirm={runRebuild}
      />
      </div>
    </Section>
  )
}
