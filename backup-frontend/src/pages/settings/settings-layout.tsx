import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { NavLink, Outlet } from 'react-router-dom'
import { Archive, Bell, Building2, Gauge, History, KeyRound, MonitorSmartphone, Send, ShieldCheck, User, Users, type LucideIcon } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAuth } from '@/features/auth/use-auth'
import { cn } from '@/lib/utils'

export type SettingsNavGroup = {
  label: string
  items: { to: string; label: string; icon: LucideIcon }[]
}

export function SettingsLayoutShell({ title, description, navLabel, groups, children }: {
  title: string
  description: string
  navLabel: string
  groups: SettingsNavGroup[]
  children?: ReactNode
}) {
  return <div className="mx-auto w-full max-w-[960px] space-y-6">
    <PageHeader title={title} description={description} />
    <div className="grid gap-6 lg:grid-cols-[220px_minmax(0,1fr)]">
      <nav aria-label={navLabel} className="space-y-6">
        {groups.map(group => <div key={group.label}>
          <h2 className="px-3 text-xs font-medium text-muted-foreground">{group.label}</h2>
          <ul className="mt-1 space-y-0.5">
            {group.items.map(item => {
              const Icon = item.icon
              return <li key={item.to}>
                <NavLink to={item.to} className={({ isActive }) => cn('flex w-full min-h-control items-center gap-3 whitespace-nowrap rounded-lg px-3 py-1.5 text-body', isActive ? 'bg-accent font-medium text-accent-foreground' : 'text-foreground hover:bg-accent')}>
                  <Icon aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
                  {item.label}
                </NavLink>
              </li>
            })}
          </ul>
        </div>)}
      </nav>
      <div className="min-w-0">
        {children ?? <Outlet />}
      </div>
    </div>
  </div>
}

export function SettingsLayout() {
  useLanguage()
  const { tenantId } = useTenant()
  const { user } = useAuth()
  const base = `/tenants/${tenantId}/settings`
  const groups: SettingsNavGroup[] = [
    {
      label: tx('Kişisel'),
      items: [
        { to: `${base}/profile`, label: tx('Profil'), icon: User },
        { to: `${base}/security`, label: tx('Güvenlik'), icon: ShieldCheck },
        { to: `${base}/sessions`, label: tx('Oturumlarım'), icon: MonitorSmartphone },
        { to: `${base}/personal-notifications`, label: tx('Bildirim tercihlerim'), icon: Bell },
      ],
    },
    {
      label: tx('Çalışma alanı'),
      items: [
        { to: `${base}/general`, label: tx('Genel'), icon: Building2 },
        { to: `${base}/members`, label: tx('Üyeler'), icon: Users },
        { to: `${base}/notifications`, label: tx('Bildirimler'), icon: Send },
        { to: `${base}/deliveries`, label: tx('Gönderim geçmişi'), icon: History },
        { to: `${base}/recovery-key`, label: tx('Kurtarma anahtarı'), icon: KeyRound },
        { to: `${base}/bandwidth`, label: tx('Yükleme hızı sınırı'), icon: Gauge },
      ],
    },
    ...(user?.role === 'PlatformAdmin' ? [{
      label: tx('Platform'),
      items: [
        { to: `${base}/retention`, label: tx('Saklama süresi'), icon: Archive },
      ],
    }] : []),
  ]
  return <SettingsLayoutShell title={tx('Ayarlar')} description={tx('Kişisel ve çalışma alanı ayarlarınızı yönetin.')} navLabel={tx('Ayar bölümleri')} groups={groups} />
}
