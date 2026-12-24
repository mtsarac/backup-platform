import { tx, useLanguage } from '@/lib/i18n'
import { useId, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { AlertDialog, AlertDialogHeader, AlertDialogPopup, DialogBody, DialogFooter } from '@/components/ui/dialog-parts'
import { Button } from '@/components/ui/button'
import { controlClass } from '@/components/ui/form-styles'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { useLargeScreen } from '@/hooks/use-large-screen'
import type { ErrorDescription, ErrorScope } from '@/lib/api/failure-messages'

export interface Consequence { what: ReactNode; who: ReactNode; reversible: ReactNode }

interface ConfirmProps {
  open: boolean
  onClose: () => void
  title: string
  consequence: Consequence
  pending: boolean
  error?: unknown
  errorScope?: ErrorScope
  onConfirm: () => void
  confirmLabel: string
  confirmDisabled?: boolean
  destructive: boolean
  children?: ReactNode
  name?: string
  desktopException?: boolean
  finalFocus?: () => boolean
}

const isDescribed = (error: unknown): error is ErrorDescription => typeof error === 'object' && error !== null && 'what' in error

function Consequences({ consequence }: { consequence: Consequence }) {
  return <dl className="space-y-2 text-sm">
    {([[tx("Ne olacak?"), consequence.what], [tx("Kimleri etkiler?"), consequence.who], [tx("Geri alınabilir mi?"), consequence.reversible]] as const).map(([label, text]) => <div key={label}>
      <dt className="font-medium text-foreground">{label}</dt>
      <dd className="text-muted-foreground">{text}</dd>
    </div>)}
  </dl>
}

function Body({ title, consequence, pending, error, errorScope, onConfirm, confirmLabel, confirmDisabled, destructive, children, name, desktopException, finalFocus }: Omit<ConfirmProps, 'open' | 'onClose'>) {
  const large = useLargeScreen()
  const cancelRef = useRef<HTMLButtonElement>(null)
  const inputId = useId()
  const [typed, setTyped] = useState('')
  const blockedByWidth = !large && !desktopException
  const blocked = pending || confirmDisabled || blockedByWidth || (name !== undefined && typed !== name)
  function submit(event: FormEvent) { event.preventDefault(); event.stopPropagation(); if (!blocked) onConfirm() }
  return <AlertDialogPopup size="md" initialFocus={name === undefined ? cancelRef : undefined} finalFocus={finalFocus}>
    <AlertDialogHeader title={title} />
    <form onSubmit={submit} className="contents">
      <DialogBody>
        <AlertDialog.Description render={<div />} className="text-sm"><Consequences consequence={consequence} /></AlertDialog.Description>
        {children}
        {blockedByWidth && <DesktopNotice />}
        {name !== undefined && <div className="space-y-1">
          <label htmlFor={inputId} className="block text-sm font-medium text-foreground">{tx("Onaylamak için adı yazın: {0}", { "0": name })}</label>
          <input id={inputId} value={typed} onChange={event => setTyped(event.target.value)} disabled={pending} autoComplete="off" spellCheck={false} className={`${controlClass} w-full font-mono`} />
        </div>}
        {error ? isDescribed(error) ? <ErrorNotice {...error} /> : <ErrorNotice error={error} scope={errorScope} /> : null}
      </DialogBody>
      <DialogFooter>
        <AlertDialog.Close render={<Button ref={cancelRef} type="button" variant="outline" disabled={pending} />}>{tx("Vazgeç")}</AlertDialog.Close>
        <Button type="submit" variant={destructive ? 'destructive' : undefined} disabled={blocked}>{pending ? tx('İşleniyor…') : confirmLabel}</Button>
      </DialogFooter>
    </form>
  </AlertDialogPopup>
}

export function ConfirmDialog({ open, onClose, pending, ...body }: ConfirmProps) {
  useLanguage()
  return <AlertDialog.Root open={open} onOpenChange={(next, details) => { if (!next && !pending && (details.reason === 'close-press' || details.reason === 'escape-key')) onClose() }}>
    <AlertDialog.Portal>
      <AlertDialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
      <Body pending={pending} {...body} />
    </AlertDialog.Portal>
  </AlertDialog.Root>
}
