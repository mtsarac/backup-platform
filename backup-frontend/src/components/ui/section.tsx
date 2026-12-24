import { tx, useLanguage } from '@/lib/i18n'
import { useId, type ReactNode, type Ref } from 'react'
import { cn } from '@/lib/utils'
import { cardClass } from '@/components/ui/card'
import { TooltipText } from './tooltip-text'

export function Section({ title, description, actions, children, plain, flush, className, headerClassName, tone = 'default', headingLevel = 2, headingRef }: {
  title?: ReactNode; description?: ReactNode; actions?: ReactNode; children?: ReactNode; plain?: boolean; flush?: boolean; className?: string; headerClassName?: string; tone?: 'default' | 'danger'; headingLevel?: 2 | 3; headingRef?: Ref<HTMLHeadingElement>
}) {
  useLanguage()
  const id = useId()
  const Heading = headingLevel === 3 ? 'h3' : 'h2'
  const framed = !plain && !flush
  const labelledBy = title ? id : undefined
  const content = <>
    {(title || actions) && <div className={cn('flex flex-wrap items-start justify-between gap-6', plain && !flush && 'border-b border-border pb-2', headerClassName)}>
      <div className="min-w-0 space-y-1">
        {title && <Heading ref={headingRef} tabIndex={headingRef ? -1 : undefined} id={id} className="text-lg font-semibold text-foreground">{title}</Heading>}
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
      </div>
      {actions && <div className="flex shrink-0 flex-wrap items-center gap-2">{actions}</div>}
    </div>}
    {children !== undefined && <div data-slot={flush && plain ? 'table-frame' : undefined} className={cn('empty:hidden', flush && (!plain ? 'space-y-3' : 'overflow-hidden rounded-lg border border-border bg-background **:data-[slot=data-table]:rounded-none **:data-[slot=data-table]:border-0'), (title || actions) && (flush ? 'mt-3' : 'pt-4'))}>{children}</div>}
  </>
  return <section data-slot={framed ? 'card' : undefined} data-tone={tone === 'danger' ? tone : undefined} aria-labelledby={labelledBy} className={cn('min-w-0', framed && [cardClass, 'p-6 **:data-[slot=card]:border-0 **:data-[slot=card]:bg-transparent **:data-[slot=card]:p-0'], tone === 'danger' && !flush && cn('border-destructive/30', !framed && 'rounded-lg border p-4'), className)}>{content}</section>
}

export function SettingRows({ children }: { children: ReactNode }) {
  return <dl className="@container divide-y divide-border">{children}</dl>
}

export function SettingRow({ name, value, action, className }: { name: string; value: ReactNode; action?: ReactNode; className?: string }) {
  return <div className={cn('flex flex-wrap items-center gap-x-4 gap-y-2 py-3 first:pt-0 last:pb-0', className)}>
    <dt className="w-full text-sm text-muted-foreground lg:@lg:w-48">{name}</dt>
    <dd tabIndex={typeof value === 'string' ? 0 : undefined} className={cn('min-w-0 flex-1 break-words text-sm text-foreground focus-visible:outline-2 focus-visible:outline-ring', typeof value === 'string' && 'lg:truncate')}>{typeof value === 'string' ? <TooltipText text={value}>{value}</TooltipText> : value}</dd>
    {action && <dd className="flex shrink-0 gap-2">{action}</dd>}
  </div>
}

export function Facts({ children, columns = 2, className }: { children: ReactNode; columns?: 1 | 2 | 3; className?: string }) {
  useLanguage()
  return <dl className={cn('grid gap-x-8 gap-y-4', columns === 2 && 'sm:grid-cols-2', columns === 3 && 'sm:grid-cols-2 lg:grid-cols-3', className)}>{children}</dl>
}

export function Fact({ label, hint, children }: { label: ReactNode; hint?: ReactNode; children: ReactNode }) {
  useLanguage()
  return <div className="min-w-0"><dt className="text-sm text-muted-foreground">{tx(label)}</dt><dd className="mt-0.5 break-words text-sm text-foreground">{children}{hint && <p className="mt-0.5 text-sm text-muted-foreground">{hint}</p>}</dd></div>
}
