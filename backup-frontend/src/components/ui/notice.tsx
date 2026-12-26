import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Info, OctagonAlert } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { type ErrorDescription, type ErrorScope, actionLabel, describeError, describeFailure } from '@/lib/api/failure-messages'
import { Button } from '@/components/ui/button'
import { Disclosure } from '@/components/ui/disclosure'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { cn } from '@/lib/utils'
import { DesktopRequiredError } from '@/lib/desktop-only'

const tones = {
  info: { icon: Info, box: 'border-border bg-muted', text: 'text-muted-foreground' },
  success: { icon: CheckCircle2, box: 'border-success/30 bg-success/10', text: 'text-success' },
  warning: { icon: AlertTriangle, box: 'border-warning/30 bg-warning/10', text: 'text-warning' },
  error: { icon: OctagonAlert, box: 'border-destructive/30 bg-destructive/10', text: 'text-destructive' },
} as const

export function Notice({ tone = 'info', title, children, action, className, role = 'status' }: {
  tone?: Exclude<keyof typeof tones, 'error'>; title?: ReactNode; children?: ReactNode; action?: ReactNode; className?: string; role?: 'status' | 'alert'
}) {
  const { icon: Icon, box, text } = tones[tone]
  return <div role={role} className={cn('flex gap-3 rounded-lg border px-4 py-3', box, className)}>
    <Icon aria-hidden="true" className={cn('mt-0.5 size-5 shrink-0', text)} />
    <div className="min-w-0 flex-1 space-y-0.5">
      {title && <p className={cn('font-medium', text)}>{title}</p>}
      {children && <div className="text-sm text-foreground">{children}</div>}
    </div>
    {action && <div className="shrink-0 self-center">{action}</div>}
  </div>
}

export function DesktopNotice({ className, role = 'status' }: { className?: string; role?: 'status' | 'alert' }) {
  useLanguage()
  return <Notice className={className} role={role}>{tx('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.')}</Notice>
}

type ErrorNoticeProps = {
  title?: ReactNode
  children?: ReactNode
  onRetry?: () => void
  onAction?: () => void
  control?: ReactNode
  trust?: { note: string; onConfirm: () => void; pending?: boolean }
  className?: string
} & (
  | { error: unknown; scope?: ErrorScope }
  | { failureCode: string | null | undefined; scope?: ErrorScope }
  | (Omit<ErrorDescription, 'technical'> & Partial<Pick<ErrorDescription, 'technical'>>)
)

export function ErrorNotice(props: ErrorNoticeProps) {
  useLanguage()
  if ('error' in props && props.error instanceof DesktopRequiredError) return <DesktopNotice role="alert" className={props.className} />
  const { what, dataImpact, action, actionKind, technical = [], certificateUntrusted, banner } = 'error' in props ? describeError(props.error, props.scope) : 'failureCode' in props ? describeFailure(props.failureCode, props.scope) : props
  if (banner === false) return <Notice tone="warning" role="alert" title={props.title} action={props.control} className={props.className}>
    {[what, dataImpact, action].filter(Boolean).join(' ')}
  </Notice>
  const { icon: Icon, box, text } = tones.error
  const run = actionKind === 'retry' ? props.onRetry ?? props.onAction : actionKind ? props.onAction ?? props.onRetry : props.onRetry
  const label = actionKind && (actionKind === 'retry' || props.onAction) ? actionLabel(actionKind) : actionLabel('retry')
  return <div role="alert" className={cn('flex gap-3 rounded-lg border px-4 py-3', box, props.className)}>
    <Icon aria-hidden="true" className={cn('mt-0.5 size-5 shrink-0', text)} />
    <div className="min-w-0 flex-1 space-y-2">
      {props.title && <div className={cn('font-medium', text)}>{props.title}</div>}
      <p className="text-sm text-foreground">{[what, dataImpact, props.trust && certificateUntrusted ? undefined : action].filter(Boolean).join(' ')}</p>
      {props.children}
      {props.trust && certificateUntrusted && <>
        <p className="text-sm text-foreground">{tx("Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.")}</p>
        <Disclosure title={tx("Bu sunucunun sertifikasına yine de güven")}>
          <div className="space-y-2">
            <p className="text-foreground">{props.trust.note}</p>
            <Button type="button" variant="outline" disabled={props.trust.pending} onClick={props.trust.onConfirm}>{props.trust.pending ? tx('İşleniyor…') : tx("Güven ve yeniden dene")}</Button>
          </div>
        </Disclosure>
      </>}
      <TechnicalDetails items={technical} />
    </div>
    {(props.control || run) && <div className="shrink-0 self-center">{props.control ?? <Button type="button" variant="outline" onClick={run}>{label}</Button>}</div>}
  </div>
}
