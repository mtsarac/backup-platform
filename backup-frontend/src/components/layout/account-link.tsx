import { Settings } from 'lucide-react'
import { Link, useLocation } from 'react-router-dom'
import { useAuth } from '@/features/auth/use-auth'
import { tx, useLanguage } from '@/lib/i18n'
import { cn } from '@/lib/utils'

export function AccountLink({ collapsed = false }: { collapsed?: boolean }) {
  useLanguage()
  const { user } = useAuth()
  const active = useLocation().pathname.startsWith('/account')
  return <Link to="/account" aria-current={active ? 'page' : undefined} title={collapsed ? `${user?.displayName ?? ''} · ${tx('Ayarlar')}` : undefined}
    className={cn('flex min-h-control items-center gap-3 rounded-lg text-body transition-colors', collapsed ? 'justify-center px-0' : 'px-3 py-1.5', active ? 'bg-sidebar-accent text-sidebar-accent-foreground' : 'text-foreground hover:bg-sidebar-accent')}>
    <Settings aria-hidden="true" className={cn('size-4 shrink-0', active ? 'text-sidebar-accent-foreground' : 'text-muted-foreground')} />
    <span className={collapsed ? 'sr-only' : 'min-w-0 leading-tight'}><span className="block truncate font-medium" title={user?.displayName}>{user?.displayName}</span><span className="block text-xs text-muted-foreground">{tx('Ayarlar')}</span></span>
  </Link>
}
