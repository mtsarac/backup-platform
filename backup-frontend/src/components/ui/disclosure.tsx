import { useState, type ReactNode } from 'react'
import { ChevronRight } from 'lucide-react'
import { cn } from '@/lib/utils'

export const disclosureTriggerClass = 'flex min-h-control w-fit cursor-pointer select-none items-center gap-1 rounded-sm py-1 font-medium text-muted-foreground underline-offset-4 hover:text-foreground hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring'
export function DisclosureChevron({ className }: { className?: string }) {
  return <ChevronRight aria-hidden="true" className={cn('size-3.5 shrink-0 transition-transform', className)} />
}

export function Disclosure({ title, open, className, children }: { title: ReactNode; open?: boolean; className?: string; children: ReactNode }) {
  const [expanded, setExpanded] = useState(Boolean(open))
  const [wanted, setWanted] = useState(Boolean(open))
  if (Boolean(open) !== wanted) { setWanted(Boolean(open)); if (open) setExpanded(true) }
  return <details open={expanded} onToggle={event => setExpanded(event.currentTarget.open)} className={cn('group text-sm', className)}>
    <summary className={cn(disclosureTriggerClass, 'list-none group-open:text-foreground [&::-webkit-details-marker]:hidden')}>
      <DisclosureChevron className="group-open:rotate-90" />{title}
    </summary>
    <div className="mt-2 border-l-2 border-border pl-4">{children}</div>
  </details>
}
