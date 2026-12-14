import { useState } from 'react'
import { ChevronLeft, ChevronRight } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { FilterField } from '@/components/ui/filters'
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

function DayPicker({ label, value, min, max, onCommit }: { label: string; value: string; min?: string; max?: string; onCommit: (value: string) => void }) {
  useLanguage()
  const locale = currentLocale()
  const selected = parseDay(value)
  const [open, setOpen] = useState(false)
  const [month, setMonth] = useState(() => selected ?? new Date())
  const year = month.getFullYear()
  const monthIndex = month.getMonth()
  const first = new Date(year, monthIndex, 1)
  const daysInMonth = new Date(year, monthIndex + 1, 0).getDate()
  const leadBlanks = (first.getDay() + 6) % 7
  const weekdays = Array.from({ length: 7 }, (_, i) => new Intl.DateTimeFormat(locale, { weekday: 'short' }).format(new Date(2024, 0, 1 + i)))
  const monthLabel = new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).format(first)
  const moveMonth = (delta: number) => setMonth(new Date(year, monthIndex + delta, 1))
  const choose = (date: Date) => { onCommit(dayValue(date)); setOpen(false) }
  const triggerText = selected ? formatDateOnly(selected) : tx('Tarih seç')
  return <FilterField label={label}>
    <Popover open={open} onOpenChange={(next) => { if (next) setMonth(selected ?? new Date()); setOpen(next) }}>
      <PopoverTrigger render={<Button type="button" variant="outline" className="w-full justify-start font-normal" aria-label={`${label}: ${triggerText}`} />} >
        {selected ? triggerText : <span className="text-muted-foreground">{triggerText}</span>}
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72">
        <div className="space-y-2">
          <div className="flex items-center justify-between">
            <Button type="button" variant="ghost" size="icon" aria-label={tx('Önceki ay')} onClick={() => moveMonth(-1)}><ChevronLeft aria-hidden="true" className="size-4" /></Button>
            <p className="text-sm font-medium">{monthLabel}</p>
            <Button type="button" variant="ghost" size="icon" aria-label={tx('Sonraki ay')} onClick={() => moveMonth(1)}><ChevronRight aria-hidden="true" className="size-4" /></Button>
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
              return <Button key={iso} type="button" size="sm" variant={isSelected ? 'default' : 'ghost'} aria-label={formatDay(date)} aria-pressed={isSelected || undefined} disabled={(min !== undefined && iso < min) || (max !== undefined && iso > max)} onClick={() => choose(date)}>{i + 1}</Button>
            })}
          </div>
          <div className="flex justify-end border-t border-border pt-2">
            <Button type="button" variant="ghost" size="sm" disabled={!value} onClick={() => { onCommit(''); setOpen(false) }}>{tx('Tarihi temizle')}</Button>
          </div>
        </div>
      </PopoverContent>
    </Popover>
  </FilterField>
}

export function DateRangeFilter({ from, to, fromLabel, toLabel, onChange }: { from: string; to: string; fromLabel: string; toLabel: string; onChange: (which: 'from' | 'to', value: string) => void }) {
  useLanguage()
  return <>
    <DayPicker label={fromLabel} value={from} max={to || undefined} onCommit={value => onChange('from', value)} />
    <DayPicker label={toLabel} value={to} min={from || undefined} onCommit={value => onChange('to', value)} />
    {isInvertedRange(from, to) && <p role="alert" className="text-sm text-error sm:col-span-2 xl:col-span-4">{tx('Başlangıç tarihi bitiş tarihinden sonra olamaz.')}</p>}
  </>
}
