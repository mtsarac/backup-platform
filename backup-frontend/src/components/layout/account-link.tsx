import { useState } from 'react'
import { LogOut, Settings } from 'lucide-react'
import { Link, useLocation } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { useAuth } from '@/features/auth/use-auth'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
import { cn } from '@/lib/utils'

export function AccountLink({ collapsed = false }: { collapsed?: boolean }) {
  useLanguage()
  const { user, logout } = useAuth()
  const active = useLocation().pathname.startsWith('/account')
  const [error, setError] = useState<ErrorDescription | null>(null)
  const [busy, setBusy] = useState(false)
  async function signOut() { setBusy(true); setError(null); try { await logout() } catch (signOutError) { setError(describeError(signOutError)) } finally { setBusy(false) } }
  return <div className={cn(collapsed ? 'flex flex-col items-center gap-1' : 'space-y-2')}>
    <div className={cn('flex items-center gap-1', collapsed && 'flex-col')}>
      <Link to="/account" aria-current={active ? 'page' : undefined} title={collapsed ? `${user?.displayName ?? ''} · ${tx('Ayarlar')}` : undefined}
        className={cn('flex min-h-control flex-1 items-center gap-3 rounded-lg text-body transition-colors', collapsed ? 'justify-center px-0' : 'px-3 py-1.5', active ? 'bg-sidebar-accent text-sidebar-accent-foreground' : 'text-foreground hover:bg-sidebar-accent')}>
        <Settings aria-hidden="true" className={cn('size-4 shrink-0', active ? 'text-sidebar-accent-foreground' : 'text-muted-foreground')} />
        <span className={collapsed ? 'sr-only' : 'min-w-0 leading-tight'}><span className="block truncate font-medium" title={user?.displayName}>{user?.displayName}</span><span className="block text-xs text-muted-foreground">{tx('Ayarlar')}</span></span>
      </Link>
      <Button type="button" variant="ghost" size="icon" disabled={busy} aria-label={tx('Çıkış')} title={tx('Çıkış')} onClick={() => { void signOut() }}>
        <LogOut aria-hidden="true" className="size-4" />
      </Button>
    </div>
    {error && <ErrorNotice {...error} />}
  </div>
}
