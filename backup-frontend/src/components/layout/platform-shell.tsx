import { tx, useLanguage } from '@/lib/i18n'
import { Outlet } from 'react-router-dom'
import { PlatformSidebar } from './platform-sidebar'
import { ShellFrame } from './shell-frame'
import { ShellBar } from './top-bar'

function PlatformTopBar({ onMenuToggle, collapsed, onCollapseToggle }: { onMenuToggle: () => void; collapsed?: boolean; onCollapseToggle?: () => void }) {
  useLanguage()
  return <ShellBar onMenuToggle={onMenuToggle} collapsed={collapsed} onCollapseToggle={onCollapseToggle} context={<span className="text-sm font-medium text-foreground">{tx("Platform yönetimi")}</span>} />
}

export function PlatformShell() {
  return <ShellFrame Sidebar={PlatformSidebar} TopBar={PlatformTopBar}><Outlet /></ShellFrame>
}
