import { useState } from 'react'
import { LogOut } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Fact, Facts } from '@/components/ui/section'
import { useAuth } from '@/features/auth/use-auth'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'

/** Profile facts come from the signed-in user the auth provider already holds; nothing else is fetched or invented. */
export function AccountPage() {
  useLanguage()
  const { user, logout } = useAuth()
  const [error, setError] = useState<ErrorDescription | null>(null)
  const [busy, setBusy] = useState(false)
  async function signOut() { setBusy(true); setError(null); try { await logout() } catch (error) { setError(describeError(error)) } finally { setBusy(false) } }
  return <div className="space-y-6">
    <PageHeader title={tx('Hesap')} description={tx('Oturum açtığınız hesabın bilgileri.')} />
    <Facts columns={1}><Fact label={tx('Görünen ad')}>{user?.displayName}</Fact></Facts>
    <div><Button variant="outline" disabled={busy} onClick={() => { void signOut() }}><LogOut aria-hidden="true" className="size-4" />{tx('Çıkış')}</Button></div>
    {error && <ErrorNotice {...error} />}
  </div>
}
