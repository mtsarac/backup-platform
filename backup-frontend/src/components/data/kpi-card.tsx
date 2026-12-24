import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { LucideIcon } from 'lucide-react'
import { Card } from '@/components/ui/card'
import { cn } from '@/lib/utils'

interface KpiCardProps {
  label: string
  value: ReactNode
  hint?: ReactNode
  icon?: LucideIcon
  to?: string
  bare?: boolean
  className?: string
}

export function KpiCard({ label, value, hint, icon: Icon, to, bare, className }: KpiCardProps) {
  useLanguage()
  const body = <>
    <div className="flex items-center justify-between gap-3">
      <div className="text-sm font-medium text-muted-foreground">{tx(label)}</div>
      {Icon && <Icon aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />}
    </div>
    <div className="mt-2 text-3xl font-semibold tabular-nums text-foreground">{value}</div>
    {hint && <p className="mt-1 text-sm text-muted-foreground">{hint}</p>}
  </>
  if (bare && to) return <Link to={to} className={cn('block cursor-pointer p-6 hover:bg-muted focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring', className)}>{body}</Link>
  if (bare) return <div className={cn('p-6', className)}>{body}</div>
  if (to) return <Card as={Link} to={to} padding="lg" className={cn('block cursor-pointer hover:bg-muted focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring', className)}>{body}</Card>
  return <Card padding="lg" className={className}>{body}</Card>
}
