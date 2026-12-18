import { tx, useLanguage } from '@/lib/i18n'
import { type ComponentType, type ReactNode } from 'react'
import { X } from 'lucide-react'
import { Link, matchPath, useLocation } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { Dialog } from '@/components/ui/dialog-parts'
import { isFeatureEnabled, type FeatureKey } from '@/features/feature-flags/feature-flags'
import { cn } from '@/lib/utils'

export interface NavItem { label: string; to: string; icon: ComponentType<{ className?: string }>; end?: boolean; feature?: FeatureKey; activeFor?: readonly string[] }

function isActive(item: NavItem, pathname: string) {
  return !!matchPath({ path: item.to, end: item.end ?? false }, pathname) || !!item.activeFor?.some((prefix) => !!matchPath({ path: prefix, end: false }, pathname))
}
export interface NavGroup { heading?: string; items: readonly NavItem[] }

function Brand({ icon: Icon, title, caption, compact }: { icon: ComponentType<{ className?: string }>; title: string; caption: string; compact?: boolean }) {
  useLanguage()
  return <div className="flex items-center gap-3">
    <span className="flex size-7 shrink-0 items-center justify-center rounded-lg bg-primary text-primary-foreground"><Icon aria-hidden="true" className="size-4" /></span>
    {!compact && <span className="min-w-0 leading-tight"><span className="block truncate font-semibold text-foreground">{title}</span><span className="block truncate text-xs text-muted-foreground">{caption}</span></span>}
  </div>
}

function SidebarContent({ brand, label, groups, footer, onClose, collapsed = false }: { brand: { icon: ComponentType<{ className?: string }>; title: string; caption: string }; label: string; groups: readonly NavGroup[]; footer?: ReactNode; onClose?: () => void; collapsed?: boolean }) {
  useLanguage()
  const { pathname } = useLocation()
  return <>
    <div className={cn('flex h-14 shrink-0 items-center', collapsed ? 'justify-center px-2' : 'justify-between px-5')}>
      <Brand {...brand} compact={collapsed} />
      {onClose && <Button variant="ghost" size="icon" onClick={onClose} aria-label={tx("Menüyü kapat")} ><X /></Button>}
    </div>
    <nav aria-label={label} className={cn('flex-1 space-y-4 overflow-y-auto py-3', collapsed ? 'px-2' : 'px-3')}>
      {groups.map((group, index) => <div key={group.heading ?? index} role={group.heading ? 'group' : undefined} aria-label={group.heading}>
        {group.heading && !collapsed && <p aria-hidden="true" className="mb-1 px-3 text-xs font-medium text-muted-foreground">{group.heading}</p>}
        <ul className="space-y-0.5">{group.items.filter((item) => !item.feature || isFeatureEnabled(item.feature)).map((item) => {
          const active = isActive(item, pathname)
          return <li key={item.to}>
            <Link to={item.to} onClick={onClose} aria-current={active ? 'page' : undefined} title={collapsed ? tx(item.label) : undefined}
              className={cn('flex w-full min-h-control items-center gap-3 rounded-lg text-body transition-colors', collapsed ? 'justify-center px-0' : 'px-3', active ? 'bg-sidebar-accent font-semibold text-sidebar-accent-foreground' : 'text-foreground hover:bg-sidebar-accent')}>
              <item.icon className={cn('size-4 shrink-0', active ? 'text-sidebar-accent-foreground' : 'text-muted-foreground')} /><span className={collapsed ? 'sr-only' : 'min-w-0 truncate'}>{tx(item.label)}</span>
            </Link>
          </li>
        })}</ul>
      </div>)}
    </nav>
    {footer && <div onClick={event => { if (onClose && (event.target as HTMLElement).closest('a, button, input, select, textarea, [role="button"]')) onClose() }} className={cn('shrink-0 border-t border-sidebar-border', collapsed ? 'p-2' : 'p-3')}>{footer}</div>}
  </>
}

export function SidebarFrame({ mobileOpen, onMobileClose, dialogLabel, collapsed = false, ...content }: { mobileOpen?: boolean; onMobileClose?: () => void; dialogLabel: string; collapsed?: boolean; brand: { icon: ComponentType<{ className?: string }>; title: string; caption: string }; label: string; groups: readonly NavGroup[]; footer?: ReactNode }) {
  useLanguage()
  return <>
    <aside id="app-sidebar" className={cn('hidden shrink-0 border-r border-sidebar-border bg-sidebar text-foreground lg:block', collapsed ? 'w-16' : 'w-68')}>
      <div className={cn('sticky top-0 flex h-svh flex-col', collapsed ? 'w-16' : 'w-68')}><SidebarContent {...content} collapsed={collapsed} /></div>
    </aside>
    <Dialog.Root open={!!mobileOpen} onOpenChange={open => { if (!open) onMobileClose?.() }}>
      <Dialog.Portal>
        <Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
        <Dialog.Popup aria-label={dialogLabel} className="fixed inset-y-0 left-0 z-50 flex h-svh w-72 max-w-[85vw] flex-col bg-sidebar text-foreground outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"><SidebarContent {...content} onClose={onMobileClose} /></Dialog.Popup>
      </Dialog.Portal>
    </Dialog.Root>
  </>
}
