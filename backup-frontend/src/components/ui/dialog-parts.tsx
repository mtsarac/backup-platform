import type { ComponentProps, KeyboardEvent, ReactNode } from 'react'
import { Dialog } from '@base-ui/react/dialog'
import { AlertDialog } from '@base-ui/react/alert-dialog'
import { cn } from '@/lib/utils'

export { Dialog, AlertDialog }

const focusable = 'a[href],button:not([disabled]),input:not([disabled]):not([type=hidden]),select:not([disabled]),textarea:not([disabled]),summary,[tabindex]:not([tabindex="-1"])'

const isRadio = (element: Element): element is HTMLInputElement => element instanceof HTMLInputElement && element.type === 'radio'

function tabbable(popup: HTMLElement) {
  const found = [...popup.querySelectorAll<HTMLElement>(focusable)].filter(element => !element.matches(':disabled') && (element.checkVisibility?.() ?? true))
  return found.filter(element => {
    if (!isRadio(element) || !element.name) return true
    const group = found.filter(other => isRadio(other) && other.name === element.name) as HTMLInputElement[]
    return (group.find(other => other.checked) ?? group[0]) === element
  })
}

function keepTabInside(event: KeyboardEvent<HTMLElement>) {
  if (event.key !== 'Tab' || event.defaultPrevented) return
  const items = tabbable(event.currentTarget)
  const first = items[0], last = items[items.length - 1]
  if (!first || !last) { event.preventDefault(); return }
  const active = document.activeElement
  if (event.shiftKey && (active === first || active === event.currentTarget)) { event.preventDefault(); last.focus() }
  else if (!event.shiftKey && active === last) { event.preventDefault(); first.focus() }
}

const sizes = { md: 'max-w-md', lg: 'max-w-lg', xl: 'max-w-2xl' } as const
const popupBase = 'fixed left-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-lg border border-border bg-popover text-popover-foreground shadow-lg'

export function DialogPopup({ size = 'md', className, onKeyDown, children, ...props }: { size?: keyof typeof sizes; className?: string } & Omit<ComponentProps<typeof Dialog.Popup>, 'className'>) {
  return <Dialog.Popup {...props} onKeyDown={event => { onKeyDown?.(event); keepTabInside(event) }}
    className={cn(popupBase, sizes[size], className)}>{children}</Dialog.Popup>
}

export function SheetPopup({ className, onKeyDown, children, ...props }: { className?: string } & Omit<ComponentProps<typeof Dialog.Popup>, 'className'>) {
  return <Dialog.Popup {...props} onKeyDown={event => { onKeyDown?.(event); keepTabInside(event) }}
    className={cn('fixed inset-y-0 right-0 z-50 flex h-full w-[27.5rem] max-w-[100vw] flex-col overflow-hidden border-l border-border bg-popover text-popover-foreground shadow-lg', className)}>{children}</Dialog.Popup>
}

export function DialogHeader({ title, description }: { title: ReactNode; description?: ReactNode }) {
  return <div className="shrink-0 space-y-1 px-6 pb-2 pt-6">
    <Dialog.Title className="text-lg font-semibold text-foreground">{title}</Dialog.Title>
    {description && <Dialog.Description className="text-sm text-muted-foreground">{description}</Dialog.Description>}
  </div>
}

export function DialogBody({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cn('min-h-0 flex-1 space-y-4 overflow-y-auto px-6 py-2', className)}>{children}</div>
}

export function DialogFooter({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cn('flex shrink-0 flex-wrap justify-end gap-2 border-t border-border px-6 py-4', className)}>{children}</div>
}

export function AlertDialogPopup({ size = 'md', className, onKeyDown, children, ...props }: { size?: keyof typeof sizes; className?: string } & Omit<ComponentProps<typeof AlertDialog.Popup>, 'className'>) {
  return <AlertDialog.Popup {...props} onKeyDown={event => { onKeyDown?.(event); keepTabInside(event) }}
    className={cn(popupBase, sizes[size], className)}>{children}</AlertDialog.Popup>
}

export function AlertDialogHeader({ title, description }: { title: ReactNode; description?: ReactNode }) {
  return <div className="shrink-0 space-y-1 px-6 pb-2 pt-6">
    <AlertDialog.Title className="text-lg font-semibold text-foreground">{title}</AlertDialog.Title>
    {description && <AlertDialog.Description className="text-sm text-muted-foreground">{description}</AlertDialog.Description>}
  </div>
}
