import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { Button } from '@/components/ui/button'
import { controlClass } from '@/components/ui/form-styles'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'

export const filterControlClass = `${controlClass} w-full text-sm`

export function Filters({ label, children, onClear, footer }: { label: string; children: ReactNode; onClear?: () => void; footer?: ReactNode }) {
  useLanguage()
  return <section aria-label={label} className="@container space-y-3">
    <div className="flex flex-wrap items-end gap-4">{children}</div>
    {(onClear || footer) && <div className="flex flex-wrap items-center gap-3">{onClear && <Button variant="outline" size="sm" onClick={onClear}>{tx("Filtreleri temizle")}</Button>}{footer}</div>}
  </section>
}

export function FilterField({ label, children, className }: { label: string; children: ReactNode; className?: string }) {
  useLanguage()
  return <label className={`block min-w-0 flex-1 basis-48 space-y-1 text-sm font-medium text-foreground ${className ?? ''}`}>{tx(label)}{children}</label>
}

export function FilterSelect({ label, value, onChange, options }: { label: string; value: string; onChange: (value: string) => void; options: Record<string, string> }) {
  return <Field label={label}>{control =>
    <Select value={value} onValueChange={next => onChange(next ?? '')}>
      <SelectTrigger {...control}><SelectValue>{(current: string) => options[current]}</SelectValue></SelectTrigger>
      <SelectContent>{Object.entries(options).map(([key, text]) => <SelectItem key={key} value={key}>{text}</SelectItem>)}</SelectContent>
    </Select>}
  </Field>
}
