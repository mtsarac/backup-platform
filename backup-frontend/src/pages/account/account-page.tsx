import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Card } from '@/components/ui/card'
import { Button } from '@/components/ui/button'
import { apiRequest } from '@/lib/api/client'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Fact, Facts, Section } from '@/components/ui/section'
import { AccountTabs } from '@/pages/account/account-layout'
import { useAuth } from '@/features/auth/use-auth'
import type { components } from '@/lib/api/generated'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'

type AccountDeletion = components['schemas']['AccountDeletionResponse']
const deletionKey = ['auth', 'account-deletion']

export function AccountPage({ embedded = false }: { embedded?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const { user, clearAuth } = useAuth()
  const cache = useQueryClient()
  const deletion = useQuery({ queryKey: deletionKey, queryFn: ({ signal }) => apiRequest<AccountDeletion>('me/deletion', { signal }) })
  const [confirming, setConfirming] = useState(false)
  const [deletionPending, setDeletionPending] = useState(false)
  const [deletionError, setDeletionError] = useState<unknown>(null)
  async function requestDeletion() {
    if (!large) return
    setDeletionPending(true); setDeletionError(null)
    try {
      const status = await apiRequest<AccountDeletion>('me/deletion', { method: 'POST' })
      cache.setQueryData(deletionKey, status)
      setConfirming(false)
      await clearAuth()
    } catch (error) { setDeletionError(error) } finally { setDeletionPending(false) }
  }
  async function cancelDeletion() {
    if (!large) return
    setDeletionPending(true); setDeletionError(null)
    try {
      await apiRequest<void>('me/deletion', { method: 'DELETE' })
      await cache.invalidateQueries({ queryKey: deletionKey })
    } catch (error) { setDeletionError(error) } finally { setDeletionPending(false) }
  }
  const requested = deletion.data?.requested === true
  return <div className="space-y-6">
    {!embedded && <PageHeader title={tx('Hesap')} description={tx('Oturum açtığınız hesabın bilgileri.')} tabs={<AccountTabs />} />}
    <Card padding="lg">
      <Section title={tx('Profiliniz')} description={tx('Bu çalışma alanında nasıl göründüğünüz.')}>
        <Facts columns={1}><Fact label={tx('Görünen ad')}>{user?.displayName}</Fact></Facts>
      </Section>
    </Card>
    <Section title={tx('Tehlikeli bölge')} description={tx('Hesabınızı silme talebi gönderin.')} tone="danger">
      <div className="space-y-4">
        <p className="text-sm text-muted-foreground">{tx('Silme talebi gönderdiğinizde hesabınız hemen devre dışı bırakılır ve 30 gün sonra kalıcı olarak silinir.')}</p>
        {!large && <p className="text-sm text-muted-foreground">{tx('Bu ayarı değiştirmek için masaüstü kullanın.')}</p>}
        {large && <>
        {requested ? <>
          <Facts columns={1}>
            <Fact label={tx('Talep zamanı')}>{deletion.data?.requestedAt ? formatDateTime(deletion.data.requestedAt) : tx('Bilinmiyor')}</Fact>
            <Fact label={tx('Silinme zamanı')}>{deletion.data?.deleteAfter ? formatDateTime(deletion.data.deleteAfter) : tx('Bilinmiyor')}</Fact>
          </Facts>
          <p className="text-sm text-muted-foreground">{tx('30 gün dolmadan talebi iptal edebilirsiniz.')}</p>
          <Button variant="outline" disabled={deletionPending} onClick={() => { void cancelDeletion() }}>{tx('Silme talebini iptal et')}</Button>
        </> : <Button variant="destructive" disabled={deletion.isPending || deletionPending} onClick={() => { setDeletionError(null); setConfirming(true) }}>{tx('Hesabımı sil')}</Button>}
        </>}
        {deletionError ? <ErrorNotice error={deletionError} /> : null}
      </div>
    </Section>
    {large && <ConfirmDialog destructive open={confirming} onClose={() => setConfirming(false)}
      title={tx('Hesabınız silinsin mi?')}
      consequence={{ what: tx('Hesabınız devre dışı bırakılır ve tüm oturumlarınız sonlandırılır.'), who: tx('Bu işlem hesabınızı ve erişiminizi etkiler.'), reversible: tx('30 gün içinde talep iptal edilirse hesabınız geri açılır; iptal edilen paylaşımlar yeniden açılmaz.') }}
      pending={deletionPending} error={deletionError} onConfirm={() => { void requestDeletion() }} confirmLabel={tx('Silme talebini gönder')} />}
  </div>
}
