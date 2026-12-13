import { ArrowLeft, ShieldCheck } from 'lucide-react'
import { Outlet } from 'react-router-dom'
import { useAuth } from '@/features/auth/use-auth'
import { tx, useLanguage } from '@/lib/i18n'
import { AccountLink } from './account-link'
import { SidebarFrame, type NavGroup } from './nav'
import { ShellFrame } from './shell-frame'
import { ShellBar } from './top-bar'

function AccountSidebar({ mobileOpen, onMobileClose, collapsed = false }: { mobileOpen?: boolean; onMobileClose?: () => void; collapsed?: boolean }) {
  useLanguage()
  const { user } = useAuth()
  const groups: NavGroup[] = [{ items: [
    { label: tx("Çalışma alanlarına dön"), to: '/', icon: ArrowLeft, end: true },
    ...(user?.role === 'PlatformAdmin' ? [{ label: tx("Platform yönetimi"), to: '/platform', icon: ShieldCheck }] : []),
  ] }]
  return <SidebarFrame mobileOpen={mobileOpen} onMobileClose={onMobileClose} collapsed={collapsed} dialogLabel={tx("Ana menü")} label={tx("Ana gezinme")} brand={{ icon: ShieldCheck, title: tx("backup-platform"), caption: tx("Hesap") }} groups={groups} footer={<AccountLink collapsed={collapsed} />} />
}

function AccountTopBar({ onMenuToggle, collapsed, onCollapseToggle }: { onMenuToggle: () => void; collapsed?: boolean; onCollapseToggle?: () => void }) {
  useLanguage()
  return <ShellBar onMenuToggle={onMenuToggle} collapsed={collapsed} onCollapseToggle={onCollapseToggle} context={<span className="text-sm font-medium text-foreground">{tx("Ayarlar")}</span>} />
}

export function AccountShell() {
  return <ShellFrame Sidebar={AccountSidebar} TopBar={AccountTopBar}><Outlet /></ShellFrame>
}
