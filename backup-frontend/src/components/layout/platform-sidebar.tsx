import { tx, useLanguage } from '@/lib/i18n'
import { ArrowLeft, Bell, Inbox, Building2, CreditCard, HardDrive, LayoutDashboard, Monitor, MonitorCog, ScrollText, Share2, ShieldCheck, Sliders, Users } from 'lucide-react'
import { platformPaths } from '@/features/platform/paths'
import { useAuth } from '@/features/auth/use-auth'
import { Badge } from '@/components/ui/badge'
import { AccountLink } from './account-link'
import { SidebarFrame, type NavGroup } from './nav'

export function PlatformSidebar({ mobileOpen, onMobileClose, collapsed = false }: { mobileOpen?: boolean; onMobileClose?: () => void; collapsed?: boolean }) {
  useLanguage()
  const { tenants } = useAuth()
  const workspaceHome = tenants[0] ? `/tenants/${encodeURIComponent(tenants[0].tenantId)}` : '/'
  const groups: NavGroup[] = [
    { heading: tx("Genel bakış"), items: [{ label: tx("Platform özeti"), to: platformPaths.root, icon: LayoutDashboard, end: true }] },
    { heading: tx("Müşteriler"), items: [
      { label: tx("Çalışma alanları"), to: platformPaths.tenants, icon: Building2 },
      { label: tx("Kullanıcılar"), to: platformPaths.users, icon: Users },
      { label: tx("Planlar"), to: platformPaths.plans, icon: CreditCard },
      { label: tx("Demo talepleri"), to: platformPaths.demoRequests, icon: Inbox },
    ] },
    { heading: tx("Altyapı"), items: [
      { label: tx("Yedekleme bilgisayarları"), to: platformPaths.agents(), icon: Monitor },
      { label: tx("Depolama"), to: platformPaths.storage, icon: HardDrive },
      { label: tx("Kota politikaları"), to: platformPaths.quotaPolicies, icon: Sliders },
    ] },
    { heading: tx("Güvenlik ve destek"), items: [
      { label: tx("Denetim kaydı"), to: platformPaths.audit(), icon: ScrollText },
      { label: tx("Paylaşılan yedekler"), to: platformPaths.shares, icon: Share2 },
    ] },
    { heading: tx("Ayarlar"), items: [
      { label: tx("Bildirim altyapısı"), to: platformPaths.notificationTransports, icon: Bell },
      { label: tx("Yedekleme bilgisayarı ayarları"), to: platformPaths.agentSettings, icon: MonitorCog },
    ] },
    { items: [{ label: tx("Çalışma alanı arayüzüne dön"), to: workspaceHome, icon: ArrowLeft, end: true }] },
  ]
  return <SidebarFrame mobileOpen={mobileOpen} onMobileClose={onMobileClose} collapsed={collapsed} dialogLabel={tx("Platform menüsü")} label={tx("Platform gezinme menüsü")} brand={{ icon: ShieldCheck, title: tx("Platform yönetimi"), caption: tx("Tüm müşteriler") }} groups={groups} footer={<div className="space-y-2">{!collapsed && <div className="px-3"><Badge tone="warning">{tx("PlatformAdmin")}</Badge></div>}<AccountLink collapsed={collapsed} /></div>} />
}
