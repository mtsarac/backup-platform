import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Menu, PanelLeftClose, PanelLeftOpen } from 'lucide-react'
import { ThemeToggle } from './theme-toggle'
import { LanguageSwitcher } from './language-switcher'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { StableText } from '@/components/ui/stable-text'
import { accountRoleLabel } from '@/features/auth/role-label'
import { useAuth } from '@/features/auth/use-auth'
import { useTenant } from '@/features/tenancy/use-tenant'
import { InAppNotifications } from '@/features/notifications/in-app'

export function ShellBar({ onMenuToggle, context, badges, collapsed, onCollapseToggle }: { onMenuToggle: () => void; context: ReactNode; badges?: ReactNode; collapsed?: boolean; onCollapseToggle?: () => void }) {
  const { user } = useAuth()
  useLanguage()
  return <>
    <header className="sticky top-0 z-10 flex min-h-14 min-w-0 flex-wrap items-center justify-between gap-x-4 gap-y-2 border-b border-border bg-background px-4 py-2 sm:px-6 lg:flex-nowrap">
      <div className="flex min-w-0 items-center gap-3 max-sm:w-full">
        <Button variant="outline" size="icon" className="lg:hidden" onClick={onMenuToggle} aria-label={tx("Menüyü aç")}><Menu aria-hidden="true" /></Button>
        {onCollapseToggle && <Button variant="outline" size="icon" className="max-lg:hidden" onClick={onCollapseToggle} aria-label={collapsed ? tx("Menüyü genişlet") : tx("Menüyü daralt")} aria-expanded={!collapsed} aria-controls="app-sidebar">{collapsed ? <PanelLeftOpen aria-hidden="true" /> : <PanelLeftClose aria-hidden="true" />}</Button>}
        {context}
      </div>
      <div className="flex min-w-0 flex-wrap items-center gap-2 lg:flex-nowrap">
        <span className="hidden items-center gap-2 sm:inline-flex">{badges}</span>
        <ThemeToggle />
        {user && <InAppNotifications key={user.userId} userId={user.userId} />}
        <LanguageSwitcher />
      </div>
    </header>
  </>
}

export function TopBar({ onMenuToggle, collapsed, onCollapseToggle }: { onMenuToggle: () => void; collapsed?: boolean; onCollapseToggle?: () => void }) {
  const { user } = useAuth()
  const { tenant } = useTenant()
  useLanguage()
  return <ShellBar onMenuToggle={onMenuToggle} collapsed={collapsed} onCollapseToggle={onCollapseToggle}
    context={<span className="min-w-0 truncate text-sm font-medium text-foreground">{tenant?.name}</span>}
    badges={<>
      {user?.role === 'PlatformAdmin' && <Link className="inline-flex min-h-control items-center justify-center whitespace-nowrap text-sm text-primary underline-offset-4 hover:underline" to="/platform"><StableText text={tx('Platform yönetimi')} /></Link>}
      {user?.role === 'PlatformAdmin' && <Badge tone="warning" className="hidden w-40 justify-center xl:inline-flex">{accountRoleLabel(user.role)}</Badge>}
    </>} />
}
