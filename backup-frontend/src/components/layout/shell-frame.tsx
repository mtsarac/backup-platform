import { tx, useLanguage } from '@/lib/i18n'
import { useState, type ComponentType, type ReactNode } from 'react'
import { cn } from '@/lib/utils'

export interface ShellSidebarProps { mobileOpen: boolean; onMobileClose: () => void; collapsed: boolean }
export interface ShellTopBarProps { onMenuToggle: () => void; collapsed: boolean; onCollapseToggle: () => void }

const COLLAPSE_KEY = 'backup-sidebar-collapsed'

function rememberedCollapse() {
  try { return localStorage.getItem(COLLAPSE_KEY) === '1' } catch { return false }
}

export function ShellFrame({ Sidebar, TopBar, children }: { Sidebar: ComponentType<ShellSidebarProps>; TopBar: ComponentType<ShellTopBarProps>; children: ReactNode }) {
  useLanguage()
  const [mobileOpen, setMobileOpen] = useState(false)
  const [collapsed, setCollapsed] = useState(rememberedCollapse)
  const toggleCollapse = () => setCollapsed((previous) => {
    const next = !previous
    try { localStorage.setItem(COLLAPSE_KEY, next ? '1' : '0') } catch { }
    return next
  })
  return <div className="flex min-h-svh bg-background">
    <a href="#main" className="sr-only focus:not-sr-only focus:fixed focus:left-3 focus:top-3 focus:z-50 focus:rounded-lg focus:bg-popover focus:px-4 focus:py-2 focus:ring-2 focus:ring-ring">{tx("Ana içeriğe geç")}</a>
    <Sidebar mobileOpen={mobileOpen} onMobileClose={() => setMobileOpen(false)} collapsed={collapsed} />
    <div className={cn('flex min-w-0 flex-1 flex-col', collapsed ? 'lg:ml-16' : 'lg:ml-68')}>
      <TopBar onMenuToggle={() => setMobileOpen((open) => !open)} collapsed={collapsed} onCollapseToggle={toggleCollapse} />
      <main id="main" tabIndex={-1} className="mx-auto w-full min-w-0 max-w-[88rem] flex-1 space-y-6 p-4 outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring sm:p-6 lg:px-8 lg:py-7">{children}</main>
    </div>
  </div>
}
