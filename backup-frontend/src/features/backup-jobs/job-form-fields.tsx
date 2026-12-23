import { useLanguage } from '@/lib/i18n'
import type { ReactNode, Ref } from 'react'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'

export function FormGrid({ children }: { children: ReactNode }) {
  useLanguage()
  return <div className="grid gap-4 md:grid-cols-2 [&>div]:min-w-0">{children}</div>
}

export function Why({ children }: { children: ReactNode }) {
  useLanguage()
  return <>{children}</>
}

export function Question({ title, why, children, headingLevel, compact, table, headingRef }: { title: string; why: string; children?: ReactNode; headingLevel?: 2 | 3; compact?: boolean; table?: boolean; headingRef?: Ref<HTMLHeadingElement> }) {
  useLanguage()
  return <Section card={!compact} flush={table} title={title} headingLevel={headingLevel} headingRef={headingRef} headerClassName={compact ? 'border-0 pb-0' : undefined} description={compact ? undefined : <Why>{why}</Why>}>{children}</Section>
}

export function PresetChoice({ label, options }: { label: string; options: readonly { text: string; pressed: boolean; onSelect: () => void }[]}) {
  useLanguage()
  return <div role="group" aria-label={label} className="flex flex-wrap gap-2 md:col-span-2">
    {options.map(option => <Button key={option.text} type="button" variant={option.pressed ? 'default' : 'outline'} aria-pressed={option.pressed} onClick={option.onSelect}>{option.text}</Button>)}
  </div>
}
