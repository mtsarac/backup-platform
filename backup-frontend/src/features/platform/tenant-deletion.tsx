import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Section } from '@/components/ui/section'
import { ApiError } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { useCompleteTenantDeletion, useForceFinishTenantDeletion, useRequestTenantDeletion, useTenantDeletion } from './hooks'
import { platformPaths } from './paths'

function describe(error: unknown) {
  if (!(error instanceof ApiError)) return error
  if (error.code === 'replicas_pending') return { what: tx("Bazı yedek kopyaları henüz silinmedi. Silme tamamlandığında yeniden deneyin; yedekleme bilgisayarı çevrimdışıysa zorla bitirebilirsiniz.") }
  if (error.code === 'secrets_unverifiable') return { what: tx("Eski veritabanı parolaları gizli bilgi sağlayıcısında denetlenemedi. Sağlayıcı erişimini düzeltip yeniden deneyin veya zorla bitirin; denetlenemeyen parolalar kayda geçer.") }
  if (error.code === 'confirmation_mismatch') return { what: tx("Yazılan ad çalışma alanının adıyla eşleşmiyor.") }
  return error
}

export function TenantDeletionSection({ tenantId, tenantName }: { tenantId: string; tenantName: string }) {
  useLanguage()
  const navigate = useNavigate()
  const [dialog, setDialog] = useState<'request' | 'complete' | 'force' | null>(null)
  const status = useTenantDeletion(tenantId)
  const request = useRequestTenantDeletion(tenantId)
  const complete = useCompleteTenantDeletion(tenantId)
  const force = useForceFinishTenantDeletion(tenantId)
  const close = () => setDialog(null)
  const deleting = status.data
  if (status.isPending) return null
  const started = status.error instanceof ApiError && status.error.status === 404
  if (!deleting && !started) return null

  if (!deleting) return <>
    <Section tone="danger" title={tx("Çalışma alanını sil")} description={tx("Kalıcıdır: yedekler, kişiler, bilgisayarlar ve saklanan parolalar silinir.")}
      actions={<Button variant="destructive" onClick={() => { request.reset(); setDialog('request') }}>{tx("Çalışma alanını sil")}</Button>} />
    <ConfirmDialog open={dialog === 'request'} onClose={close} title={tx("Çalışma alanı silinsin mi?")} name={tenantName} destructive
      consequence={{
        what: tx("“{0}” çalışma alanı silinmeye başlar: girişler ve yedekleme bilgisayarları hemen durur, yedek dosyaları silme bekleme süresinden sonra silinir.", { "0": tenantName }),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları. Başka çalışma alanlarına da bağlı kişiler orada kalır."),
        reversible: tx("Hayır. Başladıktan sonra iptal edilemez."),
      }}
      confirmLabel={tx("Silmeyi başlat")} pending={request.isPending} error={describe(request.error)}
      onConfirm={() => request.mutate(tenantName, { onSuccess: close })} />
  </>

  return <>
    <Section tone="danger" title={tx("Silme sürüyor")} description={tx("Başlangıç: {0}. Yedek dosyaları silindikten sonra silmeyi tamamlayın.", { "0": formatDateTime(deleting.requestedAt) })}
      actions={<>
        <Button variant="outline" onClick={() => { complete.reset(); setDialog('complete') }}>{tx("Silmeyi tamamla")}</Button>
        <Button variant="destructive" onClick={() => { force.reset(); setDialog('force') }}>{tx("Zorla bitir")}</Button>
      </>}>
      {deleting.pendingAgentReplicas.length === 0
        ? <p className="text-sm text-text-muted">{tx("Yedekleme bilgisayarında bekleyen silme yok.")}</p>
        : <ul className="space-y-1 text-sm">{deleting.pendingAgentReplicas.map(replica => <li key={replica.replicaId} className="flex flex-wrap gap-x-3">
          <span className="font-mono">{replica.key}</span><span className="text-text-muted">{replica.provider} · {replica.target}</span><span>{replica.abandonedAt ? tx("Doğrulanamadı") : tx("Bekliyor")}</span>
        </li>)}</ul>}
    </Section>
    <ConfirmDialog open={dialog === 'complete'} onClose={close} title={tx("Silme tamamlansın mı?")} name={tenantName} destructive
      consequence={{
        what: tx("“{0}” çalışma alanının kalan tüm verisi ve saklanan parolaları silinir.", { "0": tenantName }),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları."),
        reversible: tx("Hayır."),
      }}
      confirmLabel={tx("Silmeyi tamamla")} pending={complete.isPending} error={describe(complete.error)}
      onConfirm={() => complete.mutate(tenantName, { onSuccess: () => navigate(platformPaths.tenants) })} />
    <ConfirmDialog open={dialog === 'force'} onClose={close} title={tx("Silme zorla bitirilsin mi?")} name={tenantName} destructive
      consequence={{
        what: tx("Silinemeyen yedek kopyaları ve denetlenemeyen eski parolalar kayda geçirilir, sonra çalışma alanı silinir. Bu dosyalar depolamada kalabilir."),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları."),
        reversible: tx("Hayır."),
      }}
      confirmLabel={tx("Zorla bitir")} pending={force.isPending} error={describe(force.error)}
      onConfirm={() => force.mutate(tenantName, { onSuccess: () => navigate(platformPaths.tenants) })} />
  </>
}
