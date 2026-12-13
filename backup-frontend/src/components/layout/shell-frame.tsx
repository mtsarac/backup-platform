import { tx, useLanguage } from '@/lib/i18n'
import { useState, type ComponentType, type ReactNode } from 'react'

export interface ShellSidebarProps { mobileOpen: boolean; onMobileClose: () => void }

export function ShellFrame({ Sidebar, TopBar, children }: { Sidebar: ComponentType<ShellSidebarProps>; TopBar: ComponentType<{ onMenuToggle: () => void }>; children: ReactNode }) {
  useLanguage()
  const [mobileOpen, setMobileOpen] = useState(false)
  return <div className="flex min-h-svh bg-background">
    <a href="#main" className="sr-only focus:not-sr-only focus:fixed focus:left-3 focus:top-3 focus:z-50 focus:rounded-lg focus:bg-popover focus:px-4 focus:py-2 focus:ring-2 focus:ring-ring">{tx("Ana içeriğe geç")}</a>
    <Sidebar mobileOpen={mobileOpen} onMobileClose={() => setMobileOpen(false)} />
    <div className="flex min-w-0 flex-1 flex-col lg:ml-68">
      <TopBar onMenuToggle={() => setMobileOpen((open) => !open)} />
      <main id="main" tabIndex={-1} className="mx-auto w-full min-w-0 max-w-[88rem] flex-1 space-y-6 p-4 outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring sm:p-6 lg:px-8 lg:py-7">{children}</main>
    </div>
  </div>
}
