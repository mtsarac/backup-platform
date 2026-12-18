import { Check, LoaderCircle, Minus, X } from 'lucide-react'
import { dayLabel, dayWord, type StripDay } from '@/features/dashboard/protection'
import { tx } from '@/lib/i18n'
import { cn } from '@/lib/utils'

const cells: Record<string, { icon?: typeof Check; className: string }> = {
  Succeeded: { icon: Check, className: 'text-foreground' },
  Failed: { icon: X, className: 'text-foreground' },
  Running: { icon: LoaderCircle, className: 'text-foreground' },
  NoBackup: { icon: Minus, className: 'text-muted-foreground' },
  NoJob: { className: 'border-dashed' },
}

const legend = ['Succeeded', 'Failed', 'Running', 'NoBackup', 'NoJob'] as const

function Mark({ status }: { status: string }) {
  const cell = cells[status] ?? cells.NoBackup!
  const Icon = cell.icon
  return <span className={cn('flex size-3.5 items-center justify-center rounded-sm border border-border', cell.className)}>
    {Icon ? <Icon aria-hidden="true" className="size-3" /> : null}
  </span>
}

export function ProtectionLegend() {
  return <ul aria-label={tx('Gösterim')} className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
    {legend.map(status => <li key={status} className="flex items-center gap-1"><Mark status={status} />{dayWord(status)}</li>)}
  </ul>
}

export function ProtectionStrip({ days, jobName }: { days: StripDay[]; jobName: string }) {
  return <ul aria-label={tx('Son 14 gün · {0}', { '0': jobName })} className="flex w-[194px] max-w-full gap-0.5">
    {days.map(day => {
      const cell = cells[day.status] ?? cells.NoBackup!
      const Icon = cell.icon
      return <li key={day.date} aria-label={dayLabel(day)} className={cn('flex size-3 shrink-0 items-center justify-center rounded-sm border border-border', cell.className)}>
        {Icon ? <Icon aria-hidden="true" className="size-2.5" /> : null}
      </li>
    })}
  </ul>
}
