import { useState } from 'react'
import { ChevronDown } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { CalendarMonth } from '@/components/ui/calendar-month'
import { dayValue, parseDay } from '@/components/ui/calendar-day'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { tx, useLanguage } from '@/lib/i18n'
import { formatDateOnly } from '@/lib/format'
import { isInvertedRange } from './url-params'

export function DateRangeFilter({ from, to, fromLabel, toLabel, onChange }: { from: string; to: string; fromLabel: string; toLabel: string; onChange: (changes: Record<string, string>) => void }) {
  useLanguage()
  const [open, setOpen] = useState(false)
  const [openCount, setOpenCount] = useState(0)
  const parts = [parseDay(from), parseDay(to)].filter(Boolean).map((date) => formatDateOnly(date))
  const triggerText = `${tx('Tarih aralığı')}${parts.length ? `: ${parts.join(' - ')}` : ''}`
  const clear = () => { onChange({ from: '', to: '' }); setOpen(false) }
  return <>
    <Popover open={open} onOpenChange={(next) => { if (next) setOpenCount((count) => count + 1); setOpen(next) }}>
      <PopoverTrigger render={<Button type="button" variant="outline" size="sm" />} >
        {triggerText}
        <ChevronDown aria-hidden="true" className="size-3.5 text-muted-foreground" />
      </PopoverTrigger>
      <PopoverContent align="start" className="w-auto">
        <div className="space-y-3">
          <div className="flex flex-col gap-4 sm:flex-row">
            <CalendarMonth key={`from-${openCount}`} label={fromLabel} value={from} max={to || undefined} onDay={(date) => onChange({ from: dayValue(date) })} />
            <CalendarMonth key={`to-${openCount}`} label={toLabel} value={to} min={from || undefined} onDay={(date) => onChange({ to: dayValue(date) })} />
          </div>
          <div className="flex items-center justify-between border-t border-border pt-2">
            <Button type="button" variant="ghost" size="sm" disabled={!from && !to} onClick={clear}>{tx('Tarihi temizle')}</Button>
            <Button type="button" variant="outline" size="sm" onClick={() => setOpen(false)}>{tx('Kapat')}</Button>
          </div>
        </div>
      </PopoverContent>
    </Popover>
    {isInvertedRange(from, to) && <p role="alert" className="text-sm text-error">{tx('Başlangıç tarihi bitiş tarihinden sonra olamaz.')}</p>}
  </>
}
