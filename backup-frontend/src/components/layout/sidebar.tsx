import { Archive, Database, DatabaseBackup, Gauge, LayoutDashboard, Monitor, ShieldCheck, SlidersHorizontal } from 'lucide-react'
import { Link } from 'react-router-dom'
import { useAuth } from '@/features/auth/use-auth'
import { useTenant } from '@/features/tenancy/use-tenant'
import { AccountLink } from './account-link'
import { SidebarFrame, type NavGroup } from './nav'
import { tx, useLanguage } from '@/lib/i18n'
import { cn } from '@/lib/utils'

export function Sidebar({ mobileOpen, onMobileClose, collapsed = false }: { mobileOpen?: boolean; onMobileClose?: () => void; collapsed?: boolean }) {
  const { tenantId } = useTenant()
  const { user } = useAuth()
  useLanguage()
  const base = `/tenants/${tenantId}`
  const under = (...paths: string[]) => paths.map((path) => `${base}/${path}`)
  const groups: NavGroup[] = [
    { heading: tx("Genel"), items: [
      { label: tx("Ana sayfa"), to: base, icon: LayoutDashboard, end: true },
      { label: tx("Bilgisayarlar"), to: `${base}/agents`, icon: Monitor, activeFor: under('enrollment', 'discovery') },
      { label: tx("Yedekleme işleri"), to: `${base}/backup-jobs`, icon: Database },
      { label: tx("Yedeklemeler"), to: `${base}/backup-runs`, icon: Archive, activeFor: under('backup-runs', 'artifacts', 'restores', 'backup-shares') },
    ] },
    { heading: tx("Depolama"), items: [
      { label: tx("Depolama"), to: `${base}/storage`, icon: Gauge },
    ] },
    { heading: tx("Yönetim"), items: [
      { label: tx("Ayarlar"), to: `${base}/settings`, icon: SlidersHorizontal, activeFor: under('settings') },
    ] },
  ]
  const platformLink = user?.role === 'PlatformAdmin' && <Link to="/platform" title={collapsed ? tx("Platform yönetimi") : undefined} className={cn('flex min-h-control items-center gap-3 rounded-lg text-body text-foreground transition-colors hover:bg-sidebar-accent', collapsed ? 'justify-center px-0' : 'px-3')}>
    <ShieldCheck aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" /><span className={collapsed ? 'sr-only' : undefined}>{tx("Platform yönetimi")}</span>
  </Link>
  const footer = <div className="space-y-1">
    {platformLink}
    <AccountLink collapsed={collapsed} />
  </div>
  return <SidebarFrame mobileOpen={mobileOpen} onMobileClose={onMobileClose} collapsed={collapsed} dialogLabel={tx("Ana menü")} label={tx("Ana gezinme")} brand={{ icon: DatabaseBackup, title: tx("backup-platform"), caption: tx("Yönetim Konsolu") }} groups={groups} footer={footer} />
}
