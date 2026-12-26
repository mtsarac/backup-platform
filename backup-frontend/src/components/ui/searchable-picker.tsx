import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'
import { Check, X } from 'lucide-react'
import { foldSearch } from '@/features/lists/fold-search'
import { tx, useLanguage } from '@/lib/i18n'
import { filterControlClass } from '@/components/ui/filters'
import { Popover, PopoverContent } from '@/components/ui/popover'
import { cn } from '@/lib/utils'

export interface PickerOption {
  value: string
  label: string
  description?: string
}

export function SearchablePicker({ label, options, value, onChange, selectedLabel, placeholder, disabled, required, onSearchChange, error }: {
  label: string; options: readonly PickerOption[]; value: string; onChange: (value: string) => void
  selectedLabel?: string; placeholder?: string; disabled?: boolean; required?: boolean; onSearchChange?: (query: string) => void; error?: string
}) {
  useLanguage()
  const id = useId()
  const input = useRef<HTMLInputElement>(null)
  const [query, setQuery] = useState<string | null>(null)
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(0)
  const chosen = options.find(option => option.value === value)?.label ?? selectedLabel ?? ''
  const needle = foldSearch(query ?? '')
  const matches = options.filter(option => foldSearch(`${option.label} ${option.description ?? ''}`).includes(needle))
  const current = Math.min(active, matches.length - 1)
  const expanded = open && !disabled
  const listed = expanded && matches.length > 0
  const activeId = listed ? `${id}-${current}` : undefined
  useEffect(() => { if (activeId) document.getElementById(activeId)?.scrollIntoView?.({ block: 'nearest' }) }, [activeId])

  function close() { setOpen(false); setQuery(null); onSearchChange?.('') }
  function pick(option: PickerOption) { onChange(option.value); close() }
  function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (!open) { setOpen(true); setActive(0); return }
      setActive(Math.max(0, Math.min(matches.length - 1, current + (event.key === 'ArrowDown' ? 1 : -1))))
    } else if (event.key === 'Enter' && open) {
      event.preventDefault()
      if (matches[current]) pick(matches[current])
    } else if (event.key === 'Escape' && open) {
      event.preventDefault()
      close()
    }
  }

  return <div className="relative block min-w-0 space-y-1 text-sm font-medium text-foreground">
    <label id={`${id}-label`} htmlFor={id} className={cn(required && 'required-mark')}>{tx(label)}</label>
    <div className="relative">
      <input ref={input} id={id} role="combobox" aria-expanded={listed} aria-controls={listed ? `${id}-list` : undefined} aria-autocomplete="list" autoComplete="off"
        aria-activedescendant={activeId} aria-invalid={error ? true : undefined} aria-describedby={error ? `${id}-error` : undefined}
        className={cn(filterControlClass, value && 'pr-11')} disabled={disabled} placeholder={placeholder && tx(placeholder)}
        value={query ?? chosen}
        onFocus={event => event.currentTarget.select()}
        onClick={() => setOpen(true)}
        onChange={event => { setQuery(event.target.value); onSearchChange?.(event.target.value); setOpen(true); setActive(0) }}
        onBlur={close} onKeyDown={onKeyDown} />
      {value && !disabled && <button type="button" aria-label={tx("Seçimi temizle")} className="absolute inset-y-0 right-0 flex min-w-8 items-center justify-center rounded-r-lg text-muted-foreground hover:text-foreground"
        onClick={() => { onChange(''); close(); input.current?.focus() }}><X aria-hidden="true" className="size-4" /></button>}
    </div>
    {error && <p id={`${id}-error`} role="alert" className="text-sm text-error">{error}</p>}
    <Popover open={expanded} onOpenChange={next => { if (!next) close() }}>
      <PopoverContent anchor={input} align="start" sideOffset={4} collisionPadding={8} initialFocus={false} finalFocus={false} aria-label={tx(label)}
        className="max-h-64 w-(--anchor-width) max-w-[calc(100vw-1rem)] overflow-y-auto overscroll-contain p-1">
        {matches.length === 0 ? <div role="status" className="px-3 py-2 font-normal text-muted-foreground">{tx("Eşleşen sonuç yok")}</div>
        : <ul id={`${id}-list`} role="listbox" aria-labelledby={`${id}-label`} onMouseDown={event => event.preventDefault()} className="font-normal text-foreground">
          {matches.map((option, index) => <li key={option.value} id={`${id}-${index}`} role="option" aria-selected={option.value === value} onClick={() => pick(option)}
            className={cn('flex min-h-8 items-start gap-2 rounded-md px-3 py-2', index === current && 'bg-muted', option.value === value && 'font-medium')}>
            <Check aria-hidden="true" className={cn('mt-0.5 size-4 shrink-0', option.value !== value && 'invisible')} />
            <span className="min-w-0 flex-1">
              <span className="block break-words">{option.label}</span>
              {option.description && <span className="block break-words text-xs text-muted-foreground">{option.description}</span>}
            </span>
          </li>)}
        </ul>}
      </PopoverContent>
    </Popover>
  </div>
}
