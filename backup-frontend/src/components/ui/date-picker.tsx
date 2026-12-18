import { useState } from 'react'
import { CalendarDays } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { CalendarMonth } from '@/components/ui/calendar-month'
import { dayValue, parseDay } from '@/components/ui/calendar-day'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { formatDateOnly } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'

export function DatePicker({ id, value, onChange, describedBy, invalid, placeholder = 'Tarih seçin' }: {
  id?: string; value: string; onChange: (value: string) => void
  describedBy?: string; invalid?: boolean; placeholder?: string
}) {
  useLanguage()
  const [open, setOpen] = useState(false)
  const date = parseDay(value)
  return <Popover open={open} onOpenChange={setOpen}>
    <PopoverTrigger render={<Button type="button" variant="outline" id={id} aria-describedby={describedBy} aria-invalid={invalid} className="w-full justify-start font-normal" />}>
      <CalendarDays aria-hidden="true" className="size-4 text-muted-foreground" />
      <span className={date ? undefined : 'text-muted-foreground'}>{date ? formatDateOnly(date) : tx(placeholder)}</span>
    </PopoverTrigger>
    <PopoverContent align="start" className="w-auto">
      <CalendarMonth label={tx('Tarih')} value={value} onDay={(picked) => { onChange(dayValue(picked)); setOpen(false) }} />
      {value && <div className="border-t border-border pt-2">
        <Button type="button" variant="ghost" size="sm" onClick={() => { onChange(''); setOpen(false) }}>{tx('Tarihi temizle')}</Button>
      </div>}
    </PopoverContent>
  </Popover>
}
