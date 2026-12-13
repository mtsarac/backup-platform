import type { ReactNode } from 'react'
import { Dialog } from '@base-ui/react/dialog'
import { SheetPopup } from '@/components/ui/dialog-parts'

export function Sheet({ open, onOpenChange, children }: { open: boolean; onOpenChange: (open: boolean) => void; children: ReactNode }) {
  return <Dialog.Root open={open} onOpenChange={onOpenChange}>
    <Dialog.Portal>
      <Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
      {children}
    </Dialog.Portal>
  </Dialog.Root>
}

export { SheetPopup }
export const SheetTitle = Dialog.Title
export const SheetDescription = Dialog.Description
export const SheetClose = Dialog.Close
