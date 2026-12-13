import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { LogOut } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Fact, Facts } from '@/components/ui/section'
import { AccountTabs } from '@/pages/account/account-layout'
import { useAuth } from '@/features/auth/use-auth'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { apiRequest } from '@/lib/api/client'
import type { components } from '@/lib/api/generated'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'

type AccountDeletion = components['schemas']['AccountDeletionResponse']
const deletionKey = ['auth', 'account-deletion']

export function AccountPage() {
  useLanguage()
  const { user, logout, clearAuth } = useAuth()
  const cache = useQueryClient()
  const deletion = useQuery({ queryKey: deletionKey, queryFn: ({ signal }) => apiRequest<AccountDeletion>('me/deletion', { signal }) })
  const [error, setError] = useState<ErrorDescription | null>(null)
  const [busy, setBusy] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [deletionPending, setDeletionPending] = useState(false)
  const [deletionError, setDeletionError] = useState<unknown>(null)
  async function signOut() { setBusy(true); setError(null); try { await logout() } catch (error) { setError(describeError(error)) } finally { setBusy(false) } }
  async function requestDeletion() {
    setDeletionPending(true); setDeletionError(null)
    try {
      const status = await apiRequest<AccountDeletion>('me/deletion', { method: 'POST' })
      cache.setQueryData(deletionKey, status)
      setConfirming(false)
      await clearAuth()
    } catch (error) { setDeletionError(error) } finally { setDeletionPending(false) }
  }
  async function cancelDeletion() {
    setDeletionPending(true); setDeletionError(null)
    try {
      await apiRequest<void>('me/deletion', { method: 'DELETE' })
      await cache.invalidateQueries({ queryKey: deletionKey })
    } catch (error) { setDeletionError(error) } finally { setDeletionPending(false) }
  }
  const requested = deletion.data?.requested === true
  return <div className="space-y-6">
    <PageHeader title={tx('Hesap')} description={tx('Oturum açtığınız hesabın bilgileri.')} tabs={<AccountTabs />} />
    <Facts columns={1}><Fact label={tx('Görünen ad')}>{user?.displayName}</Fact></Facts>
    <div><Button variant="outline" disabled={busy} onClick={() => { void signOut() }}><LogOut aria-hidden="true" className="size-4" />{tx('Çıkış')}</Button></div>
    {error && <ErrorNotice {...error} />}
    <Card>
      <div className="space-y-4">
        <div className="space-y-1">
          <h2 className="font-semibold text-foreground">{tx('Hesabı sil')}</h2>
          <p className="text-sm text-muted-foreground">{tx('Silme talebi gönderdiğinizde hesabınız hemen devre dışı bırakılır ve 30 gün sonra kalıcı olarak silinir.')}</p>
        </div>
        {requested ? <>
          <Facts columns={1}>
            <Fact label={tx('Talep zamanı')}>{deletion.data?.requestedAt ? formatDateTime(deletion.data.requestedAt) : tx('Bilinmiyor')}</Fact>
            <Fact label={tx('Silinme zamanı')}>{deletion.data?.deleteAfter ? formatDateTime(deletion.data.deleteAfter) : tx('Bilinmiyor')}</Fact>
          </Facts>
          <p className="text-sm text-muted-foreground">{tx('30 gün dolmadan talebi iptal edebilirsiniz.')}</p>
          <Button variant="outline" disabled={deletionPending} onClick={() => { void cancelDeletion() }}>{tx('Silme talebini iptal et')}</Button>
        </> : <Button variant="destructive" disabled={deletion.isPending || deletionPending} onClick={() => { setDeletionError(null); setConfirming(true) }}>{tx('Hesabımı sil')}</Button>}
        {deletionError ? <ErrorNotice error={deletionError} /> : null}
      </div>
    </Card>
    <ConfirmDialog open={confirming} onClose={() => setConfirming(false)}
      title={tx('Hesabınız silinsin mi?')}
      consequence={{ what: tx('Hesabınız devre dışı bırakılır ve tüm oturumlarınız sonlandırılır.'), who: tx('Bu işlem hesabınızı ve erişiminizi etkiler.'), reversible: tx('30 gün içinde talep iptal edilirse hesabınız geri açılır; iptal edilen paylaşımlar yeniden açılmaz.') }}
      pending={deletionPending} error={deletionError} onConfirm={() => { void requestDeletion() }} confirmLabel={tx('Silme talebini gönder')} />
  </div>
}
