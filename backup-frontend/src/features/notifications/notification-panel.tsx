import { useContext, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { X } from 'lucide-react'
import { Link, useInRouterContext } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice } from '@/components/ui/notice'
import { Sheet, SheetClose, SheetDescription, SheetPopup, SheetTitle } from '@/components/ui/sheet'
import { StatusBadge } from '@/components/ui/status-badge'
import { AuthContext } from '@/features/auth/auth-context'
import type { AccountSession } from '@/features/auth/types'
import { apiRequest } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { deviceName } from '@/pages/login/device-name'
import type { InAppNotification } from './types'
import { eventTypeLabels, severityLabels, shareEventTypes } from './labels'

function reasonText(code: string | undefined): string {
  return code === 'agent_lost' ? tx('yedekleme bilgisayarıyla bağlantı kesildi')
    : code === 'timeout' ? tx('zaman aşımına uğradı')
    : code === 'authentication_failed' ? tx('kimlik doğrulaması başarısız')
    : code === 'network_denied' ? tx('sunucuya erişim ağ güvenlik politikası tarafından engellendi')
    : code === 'network_unavailable' ? tx('depolama sunucusuna ağ üzerinden ulaşılamadı')
    : code === 'secret_unavailable' ? tx('kimlik bilgisi kullanılamıyor')
    : code === 'insufficient_space' || code === 'disk_full' ? tx('depolamada yeterli boş alan yok')
    : code === 'QuotaExceeded' ? tx('depolama kotası aşıldı')
    : code === 'invalid_configuration' ? tx('bağlantı ayarı geçersiz')
    : code === 'admission_denied' ? tx('yeni yedekleme başlatılamadı')
    : tx('ayrıntılar için web konsoluna bakın')
}

function quotaStateWord(state: string | undefined): string {
  return state === 'exceeded' ? tx('aşıldı') : state === 'warning' ? tx('uyarı') : tx('kritik')
}

function describe(item: InAppNotification): string {
  const facts = item.facts ?? {}
  const name = item.subjectName
  const unknown = tx('bilinmiyor')
  if (item.phase === 'recovered') return tx('"{0}" için oluşan durum sona erdi.', { '0': name })
  if (item.type === 'security_suspicious_login') return tx('Hesabınıza tanınmayan bir cihazdan giriş yapıldı. Bu siz değilseniz oturumu sonlandırın.')
  if (item.type.startsWith('security_')) return tx('Hesabınızda bir güvenlik olayı gerçekleşti.')
  if (item.type === 'test') return tx('Bu bir test bildirimidir.')
  if (item.type === 'recipient_verification') return tx('Bir yönetici, yedekleme uyarı e-postalarının bu adrese gönderilmesini istedi. Doğrulamadan önce hiçbir şey gönderilmez.')
  if (item.type === 'backup_failed') return tx('"{0}" işinin bir yedekleme denemesi başarısız oldu ({1}).', { '0': name, '1': reasonText(facts.code) })
  if (item.type === 'backup_stale') return tx('"{0}" işi yaklaşık {1} saattir başarılı bir yedekleme tamamlamadı.', { '0': name, '1': facts.hours ?? unknown })
  if (item.type === 'agent_offline') return tx('"{0}" yedekleme bilgisayarı yaklaşık {1} dakikadır görülmedi.', { '0': name, '1': facts.minutes ?? unknown })
  if (item.type === 'quota_critical') return tx('Yedekleme depolama alanı sınırın %{0} düzeyinde ({1}).', { '0': facts.percent ?? unknown, '1': quotaStateWord(facts.state) })
  if (item.type === 'replica_degraded') return tx('"{0}" işinin son yedeği için gereken {1} doğrulanmış kopyadan yalnızca {2} tanesi var.', { '0': name, '1': facts.required ?? unknown, '2': facts.verified ?? unknown })
  if (item.type === 'storage_capacity_critical') return tx('"{0}" depolama hedefi %{1} doluluğa ulaştı (%90 kritik eşik aşıldı).', { '0': name, '1': facts.percent ?? unknown })
  if (item.type === 'backup_size_anomaly') return tx('"{0}" işinin yedeği başarıyla tamamlandı ancak boyutu olağandışı: {1} bayt (son ortalama {2} bayt, %{3} değişim). Bu yalnızca bir uyarıdır, yedeği geçersiz kılmaz.', { '0': name, '1': facts.sizeBytes ?? unknown, '2': facts.baselineBytes ?? unknown, '3': facts.deviationPercent ?? unknown })
  if (item.type === 'backup_share_created') return tx('"{0}" için bir yedek paylaşımı oluşturuldu.', { '0': name })
  if (item.type === 'backup_share_extended') return tx('"{0}" için bir yedek paylaşımının süresi uzatıldı.', { '0': name })
  if (item.type === 'backup_share_revoked') return tx('"{0}" için bir yedek paylaşımı iptal edildi.', { '0': name })
  if (item.type === 'backup_deletion_warning') return tx('Yedekleriniz {0} gün içinde silinecek.', { '0': facts.daysLeft ?? unknown })
  if (item.type === 'demo_request_created') return tx('"{0}" bir demo talebi gönderdi.', { '0': name })
  return tx('"{0}" için bir olay gerçekleşti.', { '0': name })
}

function detailRows(item: InAppNotification): [string, string][] {
  const facts = item.facts ?? {}
  const rows: [string, string][] = [[tx('Zaman'), formatDateTime(item.occurredAt)]]
  if (item.subjectKind === 'backup_job') {
    if (facts.agentName) rows.push([tx('Bilgisayar'), facts.agentName])
    rows.push([tx('Yedek işi'), item.subjectName])
  } else if (item.subjectKind === 'agent') {
    rows.push([tx('Bilgisayar'), item.subjectName])
  } else if (item.subjectKind === 'storage_connection') {
    rows.push([tx('Depolama bağlantısı'), item.subjectName])
  } else if (item.subjectKind === 'backup_share' || shareEventTypes[item.type] === true) {
    rows.push([tx('İlgili'), item.subjectName])
  } else if (item.subjectKind === 'demo_request') {
    rows.push([tx('İlgili'), item.subjectName])
  }
  if (item.type === 'backup_failed') rows.push([tx('Neden'), reasonText(facts.code)])
  if (item.type === 'quota_critical' && facts.percent) rows.push([tx('Kullanım'), `%${facts.percent}`])
  if (item.type === 'storage_capacity_critical' && facts.percent) rows.push([tx('Doluluk'), `%${facts.percent}`])
  if (item.type === 'replica_degraded' && facts.verified && facts.required) rows.push([tx('Doğrulanmış kopya'), `${facts.verified}/${facts.required}`])
  if (item.type === 'backup_stale' && facts.hours) rows.push([tx('Başarısız geçen süre'), tx('{0} saat', { '0': facts.hours })])
  if (item.type === 'agent_offline' && facts.minutes) rows.push([tx('Görülmeme süresi'), tx('{0} dakika', { '0': facts.minutes })])
  if (item.type === 'backup_deletion_warning' && facts.deadline) rows.push([tx('Son gün'), formatDateTime(facts.deadline)])
  if (item.type === 'security_suspicious_login') {
    if (facts.ipAddress) rows.push([tx('IP adresi'), facts.ipAddress])
    if (facts.device) rows.push([tx('Cihaz'), deviceName(facts.device)])
  }
  return rows
}

export function NotificationDetailPanel({ item, href, linkLabel, userId, onClose }: { item: InAppNotification; href: string | null; linkLabel: string | null; userId: string; onClose: () => void }) {
  useLanguage()
  const cache = useQueryClient()
  const auth = useContext(AuthContext)
  const inRouter = useInRouterContext()
  const [confirmingSignOut, setConfirmingSignOut] = useState(false)
  const facts = item.facts ?? {}
  const sessionId = item.type === 'security_suspicious_login' ? facts.sessionId : undefined
  const canRecognize = item.type === 'security_suspicious_login' && Boolean(facts.ipAddress && (facts.deviceHash || facts.device))
  const sessions = useQuery({ queryKey: ['auth', 'sessions'], queryFn: ({ signal }) => apiRequest<AccountSession[]>('auth/sessions', { signal }), enabled: Boolean(sessionId) })
  const currentSession = sessionId ? sessions.data?.find((session) => session.id === sessionId) : undefined
  const key = ['in-app-notifications', userId] as const
  const recognize = useMutation({
    mutationFn: () => apiRequest<void>(`notifications/in-app/${encodeURIComponent(item.id)}/recognize`, { method: 'POST' }),
    onSuccess: async () => { await cache.invalidateQueries({ queryKey: key }); onClose() },
  })
  const signOut = useMutation({
    mutationFn: () => apiRequest<void>(`auth/sessions/${encodeURIComponent(sessionId ?? '')}`, { method: 'DELETE' }),
    onSuccess: async () => {
      setConfirmingSignOut(false)
      if (currentSession?.isCurrent) { await auth?.clearAuth(); return }
      await cache.invalidateQueries({ queryKey: ['auth', 'sessions'] })
      onClose()
    },
  })
  const severity = item.severity ?? 'info'
  const level = severity === 'critical' ? 'urgent' : severity === 'warning' ? 'attention' : 'info'
  const title = item.type.startsWith('security_') ? tx('Hesap güvenliği') : (eventTypeLabels[item.type] ?? item.type)
  const panelTitle = item.type === 'security_suspicious_login' ? (eventTypeLabels[item.type] ?? item.type) : title
  const primaryLink = href && linkLabel ? (inRouter ? <Link className={buttonVariants()} to={href}>{linkLabel}</Link> : <a className={buttonVariants()} href={href}>{linkLabel}</a>) : null
  return <>
    <Sheet open onOpenChange={(open) => { if (!open) onClose() }}>
      <SheetPopup aria-labelledby="notification-panel-title">
        <div className="flex items-start gap-3 px-6 pb-2 pt-6">
          <div className="min-w-0 flex-1 space-y-2">
            <StatusBadge level={level}>{severityLabels[severity] ?? severity}</StatusBadge>
            <SheetTitle id="notification-panel-title" className="text-lg font-semibold text-foreground">{panelTitle}</SheetTitle>
          </div>
          <SheetClose render={<Button type="button" variant="ghost" size="icon" aria-label={tx('Kapat')}><X aria-hidden="true" className="size-4" /></Button>} />
        </div>
        <div className="min-h-0 flex-1 overflow-y-auto px-6 py-2">
          <SheetDescription className="text-sm text-muted-foreground">{describe(item)}</SheetDescription>
          {(recognize.error || signOut.error) && <div className="mt-4"><ErrorNotice error={recognize.error ?? signOut.error} /></div>}
          <dl className="mt-4">
            {detailRows(item).map(([label, value]) => <div key={label} className="flex items-baseline justify-between gap-6 border-b border-border py-2.5 last:border-b-0">
              <dt className="shrink-0 text-sm text-muted-foreground">{label}</dt>
              <dd className="min-w-0 break-words text-right text-sm font-medium text-foreground">{value}</dd>
            </div>)}
          </dl>
        </div>
        <div className="flex shrink-0 flex-wrap items-center gap-2 border-t border-border px-6 py-4">
          {(canRecognize || sessionId) && <div className="flex flex-wrap gap-2 max-lg:hidden">
            {canRecognize && <Button type="button" variant="outline" disabled={recognize.isPending} onClick={() => recognize.mutate()}>{tx('Bu bendim')}</Button>}
            {sessionId && <Button type="button" variant="outline" className="text-destructive hover:text-destructive" disabled={signOut.isPending} onClick={() => setConfirmingSignOut(true)}>{tx('Oturumu sonlandır')}</Button>}
          </div>}
          {primaryLink && <span className="ml-auto">{primaryLink}</span>}
        </div>
      </SheetPopup>
    </Sheet>
    <ConfirmDialog open={confirmingSignOut} onClose={() => setConfirmingSignOut(false)} title={tx('Oturum sonlandırılsın mı?')} consequence={{ what: tx('Seçilen oturum sonlandırılır.'), who: currentSession?.isCurrent ? tx('Bu cihazda çıkış yapılır.') : tx('Seçilen cihazda çıkış yapılır.'), reversible: tx('Yeniden giriş yapabilirsiniz.') }} pending={signOut.isPending} error={signOut.error} onConfirm={() => signOut.mutate()} confirmLabel={tx('Oturumu sonlandır')} />
  </>
}
