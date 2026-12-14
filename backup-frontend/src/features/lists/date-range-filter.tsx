import { useState } from 'react'
import { ChevronDown, ChevronLeft, ChevronRight } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { formatDay, formatDateOnly } from '@/lib/format'
import { dayParam, isInvertedRange } from './url-params'

function parseDay(value: string): Date | null {
  if (!dayParam(value)) return null
  const [year, month, day] = value.split('-').map(Number)
  return new Date(year!, month! - 1, day!)
}

function dayValue(date: Date): string {
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

function CalendarMonth({ label, value, min, max, onDay }: { label: string; value: string; min?: string; max?: string; onDay: (date: Date) => void }) {
  useLanguage()
  const locale = currentLocale()
  const selected = parseDay(value)
  const [month, setMonth] = useState(() => selected ?? new Date())
  const year = month.getFullYear()
  const monthIndex = month.getMonth()
  const first = new Date(year, monthIndex, 1)
  const daysInMonth = new Date(year, monthIndex + 1, 0).getDate()
  const leadBlanks = (first.getDay() + 6) % 7
  const weekdays = Array.from({ length: 7 }, (_, i) => new Intl.DateTimeFormat(locale, { weekday: 'short' }).format(new Date(2024, 0, 1 + i)))
  const monthLabel = new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).format(first)
  return <section aria-label={label} className="w-72 space-y-2">
    <p className="text-sm font-medium">{label}</p>
    <div className="flex items-center justify-between">
      <Button type="button" variant="ghost" size="icon" aria-label={`${label} ${tx('Önceki ay')}`} onClick={() => setMonth(new Date(year, monthIndex - 1, 1))}><ChevronLeft aria-hidden="true" className="size-4" /></Button>
      <p className="text-sm">{monthLabel}</p>
      <Button type="button" variant="ghost" size="icon" aria-label={`${label} ${tx('Sonraki ay')}`} onClick={() => setMonth(new Date(year, monthIndex + 1, 1))}><ChevronRight aria-hidden="true" className="size-4" /></Button>
    </div>
    <div className="grid grid-cols-7 gap-1 text-center text-xs text-muted-foreground" aria-hidden="true">
      {weekdays.map((day, index) => <span key={index}>{day}</span>)}
    </div>
    <div className="grid grid-cols-7 gap-1">
      {Array.from({ length: leadBlanks }, (_, i) => <span key={`blank-${i}`} />)}
      {Array.from({ length: daysInMonth }, (_, i) => {
        const date = new Date(year, monthIndex, i + 1)
        const iso = dayValue(date)
        const isSelected = value === iso
        return <Button key={iso} type="button" size="sm" variant={isSelected ? 'default' : 'ghost'} aria-label={formatDay(date)} aria-pressed={isSelected || undefined} disabled={(min !== undefined && iso < min) || (max !== undefined && iso > max)} onClick={() => onDay(date)}>{i + 1}</Button>
      })}
    </div>
  </section>
}

export function DateRangeFilter({ from, to, fromLabel, toLabel, onChange }: { from: string; to: string; fromLabel: string; toLabel: string; onChange: (which: 'from' | 'to', value: string) => void }) {
  useLanguage()
  const [open, setOpen] = useState(false)
  const [openCount, setOpenCount] = useState(0)
  const parts = [parseDay(from), parseDay(to)].filter(Boolean).map((date) => formatDateOnly(date))
  const triggerText = parts.length ? parts.join(' - ') : tx('Tarih aralığı')
  const clear = () => { if (from) onChange('from', ''); if (to) onChange('to', ''); setOpen(false) }
  return <>
    <Popover open={open} onOpenChange={(next) => { if (next) setOpenCount((count) => count + 1); setOpen(next) }}>
      <PopoverTrigger render={<Button type="button" variant="outline" size="sm" aria-label={`${tx('Tarih aralığı')}: ${triggerText}`} />} >
        {triggerText}
        <ChevronDown aria-hidden="true" className="size-3.5 text-muted-foreground" />
      </PopoverTrigger>
      <PopoverContent align="start" className="w-auto">
        <div className="space-y-3">
          <div className="flex flex-col gap-4 sm:flex-row">
            <CalendarMonth key={`from-${openCount}`} label={fromLabel} value={from} max={to || undefined} onDay={(date) => onChange('from', dayValue(date))} />
            <CalendarMonth key={`to-${openCount}`} label={toLabel} value={to} min={from || undefined} onDay={(date) => onChange('to', dayValue(date))} />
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
