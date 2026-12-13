import { Dialog } from '@base-ui/react/dialog'
import { X } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { CopyButton } from '@/components/ui/copy-button'
import type { TechnicalItem } from '@/components/ui/technical-details'

export function TechnicalDetailsPanel({ open, onOpenChange, items, title = tx('Teknik ayrıntılar') }: {
  open: boolean
  onOpenChange: (open: boolean) => void
  items: readonly TechnicalItem[]
  title?: string
}) {
  useLanguage()
  return <Dialog.Root open={open} onOpenChange={onOpenChange}>
    <Dialog.Portal>
      <Dialog.Backdrop className="fixed inset-0 z-50 bg-scrim data-open:animate-in data-open:fade-in-0 data-closed:animate-out data-closed:fade-out-0 motion-reduce:animate-none" />
      <Dialog.Popup className="fixed inset-y-0 right-0 z-50 flex w-full max-w-md flex-col overflow-hidden border-l border-border bg-popover text-popover-foreground shadow-lg outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring data-open:animate-in data-open:slide-in-from-right data-closed:animate-out data-closed:slide-out-to-right motion-reduce:animate-none">
        <div className="flex items-start justify-between gap-4 border-b border-border px-6 py-4">
          <Dialog.Title className="text-lg font-semibold text-foreground">{title}</Dialog.Title>
          <Dialog.Close render={<Button variant="ghost" size="icon" />}><X aria-hidden="true" className="size-4" /><span className="sr-only">{tx('Kapat')}</span></Dialog.Close>
        </div>
        <div className="min-h-0 flex-1 overflow-y-auto px-6 py-4">
          {items.length === 0 ? <p className="text-sm text-muted-foreground">{tx('Teknik ayrıntı yok.')}</p> : <dl className="space-y-3">
            {items.map(item => <div key={item.label} className="min-w-0 space-y-1">
              <dt className="text-sm text-muted-foreground">{item.label}</dt>
              <dd className="flex min-w-0 items-start gap-2">
                <span className="min-w-0 flex-1 overflow-x-auto font-mono text-xs whitespace-nowrap text-foreground">{item.value}</span>
                <CopyButton value={item.value} label={tx('{0} kopyala', { '0': item.label })} iconOnly />
              </dd>
            </div>)}
          </dl>}
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2 border-t border-border px-6 py-4">
          <CopyButton value={items.map(item => `${item.label}: ${item.value}`).join('\n')} label={tx('Tümünü kopyala')} />
          <Dialog.Close render={<Button variant="outline" />}>{tx('Kapat')}</Dialog.Close>
        </div>
      </Dialog.Popup>
    </Dialog.Portal>
  </Dialog.Root>
}
