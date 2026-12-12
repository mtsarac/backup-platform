import { tx, useLanguage } from '@/lib/i18n'
import { Navigate } from 'react-router-dom'
import { useState } from 'react'
import { LogOut } from 'lucide-react'
import { useAuth } from '@/features/auth/use-auth'
import { Button } from '@/components/ui/button'
import { EmptyState } from '@/components/ui/empty-state'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { LanguageSwitcher } from '@/components/layout/language-switcher'

export function TenantLandingPage() {
  useLanguage()
  const { user, tenants, logout } = useAuth()
  const [error, setError] = useState<ErrorDescription | null>(null)
  if (user?.role === 'PlatformAdmin') return <Navigate to="/platform" replace />
  if (tenants.length > 0) return <Navigate to={`/tenants/${tenants[0]!.tenantId}`} replace />
  return <main className="mx-auto max-w-3xl space-y-6 px-4 py-10">
    <div className="flex justify-end"><LanguageSwitcher /></div>
    <PageHeader title={user?.displayName ?? ''}
      actions={<Button variant="outline" onClick={() => { void logout().catch(error => setError(describeError(error))) }}><LogOut aria-hidden="true" className="size-4" />{tx("Çıkış")}</Button>} />
    <EmptyState message={tx("Henüz bir tenant üyeliğiniz yok")} />
    {error && <ErrorNotice {...error} />}
  </main>
}
