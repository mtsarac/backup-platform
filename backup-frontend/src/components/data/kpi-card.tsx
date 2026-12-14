import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { Card } from '@/components/ui/card'

interface KpiCardProps {
  label: string
  value: ReactNode
  hint?: ReactNode
  className?: string
}

export function KpiCard({ label, value, hint, className }: KpiCardProps) {
  useLanguage()
  return (
    <Card padding="lg" className={className}>
      <div className="text-xl font-semibold tabular-nums text-foreground">{value}</div>
      <div className="mt-1 text-sm text-muted-foreground">{tx(label)}</div>
      {hint && <p className="mt-0.5 text-sm text-muted-foreground">{hint}</p>}
    </Card>
  )
}
