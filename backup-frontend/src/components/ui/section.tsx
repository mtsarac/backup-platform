import { tx, useLanguage } from '@/lib/i18n'
import { useId, type ReactNode, type Ref } from 'react'
import { cn } from '@/lib/utils'

export function Section({ title, description, actions, children, flush, className, headerClassName, tone = 'default', headingLevel = 2, headingRef }: {
  title?: ReactNode; description?: ReactNode; actions?: ReactNode; children?: ReactNode; flush?: boolean; className?: string; headerClassName?: string; tone?: 'default' | 'danger'; headingLevel?: 2 | 3; headingRef?: Ref<HTMLHeadingElement>
}) {
  useLanguage()
  const id = useId()
  const Heading = headingLevel === 3 ? 'h3' : 'h2'
  return <section aria-labelledby={title ? id : undefined} className={cn('min-w-0', tone === 'danger' && 'rounded-lg border border-destructive/30 p-4', className)}>
    {(title || actions) && <div className={cn('flex flex-wrap items-start justify-between gap-6', !flush && 'border-b border-border pb-2', headerClassName)}>
      <div className="min-w-0 space-y-1">
        {title && <Heading ref={headingRef} tabIndex={headingRef ? -1 : undefined} id={id} className="text-lg font-semibold text-foreground">{title}</Heading>}
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
      </div>
      {actions && <div className="flex shrink-0 flex-wrap items-center gap-2">{actions}</div>}
    </div>}
    {children !== undefined && <div className={cn(flush && 'overflow-hidden rounded-lg border border-border bg-background **:data-[slot=data-table]:rounded-none **:data-[slot=data-table]:border-0', (title || actions) && (flush ? 'mt-3' : 'pt-4'))}>{children}</div>}
  </section>
}

export function Facts({ children, columns = 2 }: { children: ReactNode; columns?: 1 | 2 | 3 }) {
  useLanguage()
  return <dl className={cn('grid gap-x-8 gap-y-4', columns === 2 && 'sm:grid-cols-2', columns === 3 && 'sm:grid-cols-2 lg:grid-cols-3')}>{children}</dl>
}

export function Fact({ label, hint, children }: { label: ReactNode; hint?: ReactNode; children: ReactNode }) {
  useLanguage()
  return <div className="min-w-0"><dt className="text-sm text-muted-foreground">{tx(label)}</dt><dd className="mt-0.5 break-words text-sm text-foreground">{children}{hint && <p className="mt-0.5 text-sm text-muted-foreground">{hint}</p>}</dd></div>
}
