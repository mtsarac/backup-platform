import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Dialog, DialogBody, DialogFooter, DialogHeader, DialogPopup } from '@/components/ui/dialog-parts'
import { WorkspacesTable } from '../workspaces-table'
import type { Plan } from './types'

export function PlanWorkspacesDialog({ plan, onClose }: { plan: Plan; onClose: () => void }) {
  useLanguage()
  const title = tx('“{0}” çalışma alanları', { '0': plan.name })
  return <Dialog.Root open onOpenChange={(open) => { if (!open) onClose() }}>
    <Dialog.Portal>
      <Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
      <DialogPopup size="xl" className="max-w-4xl">
        <DialogHeader title={title} description={tx('Bu plana abone olan çalışma alanları.')} />
        <DialogBody>
          <WorkspacesTable planId={plan.planId} paramPrefix={`plan-${plan.planId}-`} caption={title}
            searchLabel={tx('Çalışma alanı ara')} emptyMessage={tx('Bu planda çalışma alanı yok.')} />
        </DialogBody>
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onClose}>{tx('Kapat')}</Button>
        </DialogFooter>
      </DialogPopup>
    </Dialog.Portal>
  </Dialog.Root>
}
