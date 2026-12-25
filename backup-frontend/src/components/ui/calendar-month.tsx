import { useState } from 'react'
import { ChevronLeft, ChevronRight } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { dayValue, parseDay } from '@/components/ui/calendar-day'
import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { formatDay } from '@/lib/format'

export function CalendarMonth({ label, value, min, max, onDay, markedDays, allowedDays }: { label: string; value: string; min?: string; max?: string; onDay: (date: Date) => void; markedDays?: ReadonlySet<string>; allowedDays?: ReadonlySet<string> }) {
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
        const hasPoint = markedDays?.has(iso) ?? false
        const disabled = (min !== undefined && iso < min) || (max !== undefined && iso > max) || (allowedDays !== undefined && !allowedDays.has(iso))
        return <Button key={iso} type="button" size="sm" variant={isSelected ? 'default' : 'ghost'} aria-label={hasPoint ? `${formatDay(date)}, ${tx('geri yükleme noktası var')}` : formatDay(date)} aria-pressed={isSelected || undefined} disabled={disabled} onClick={() => onDay(date)}>
          {hasPoint ? <span className="flex flex-col items-center leading-tight">{i + 1}<span aria-hidden="true" className="mt-0.5 size-1 rounded-full bg-current" /></span> : i + 1}
        </Button>
      })}
    </div>
  </section>
}
