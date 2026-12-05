import { tx, useLanguage } from '@/lib/i18n'
import { useId, type ReactNode } from 'react'
import { cn } from '@/lib/utils'

/** A titled part of a page: heading, then content, no box. `flush` frames the body for tables and lists that bring their own rows; `danger` frames the whole section. */
export function Section({ title, description, actions, children, flush, className, tone = 'default', headingLevel = 2 }: {
  title?: ReactNode; description?: ReactNode; actions?: ReactNode; children?: ReactNode; flush?: boolean; className?: string; tone?: 'default' | 'danger'; headingLevel?: 2 | 3
}) {
  useLanguage()
  const id = useId()
  const Heading = headingLevel === 3 ? 'h3' : 'h2'
  return <section aria-labelledby={title ? id : undefined} className={cn('min-w-0', tone === 'danger' && 'rounded-lg border border-destructive/30 p-4', className)}>
    {(title || actions) && <div className={cn('flex flex-wrap items-end justify-between gap-3', !flush && 'border-b border-border pb-2')}>
      <div className="min-w-0 space-y-0.5">
        {title && <Heading id={id} className="text-base font-semibold text-foreground">{title}</Heading>}
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>}
    {children !== undefined && <div className={cn(flush ? 'overflow-hidden rounded-lg border border-border bg-background **:data-[slot=data-table]:rounded-none **:data-[slot=data-table]:border-0' : '', (title || actions) && (flush ? 'mt-3' : 'pt-4'))}>{children}</div>}
  </section>
}

/** Label/value rows for read-only facts. Wraps instead of truncating. */
export function Facts({ children, columns = 2 }: { children: ReactNode; columns?: 1 | 2 | 3 }) {
  useLanguage()
  return <dl className={cn('grid gap-x-8 gap-y-4', columns === 2 && 'sm:grid-cols-2', columns === 3 && 'sm:grid-cols-2 lg:grid-cols-3')}>{children}</dl>
}

export function Fact({ label, hint, children }: { label: ReactNode; hint?: ReactNode; children: ReactNode }) {
  useLanguage()
  return <div className="min-w-0"><dt className="text-sm text-muted-foreground">{tx(label)}</dt><dd className="mt-0.5 break-words text-sm text-foreground">{children}{hint && <p className="mt-0.5 text-sm text-muted-foreground">{hint}</p>}</dd></div>
}
