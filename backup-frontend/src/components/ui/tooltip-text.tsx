import { useCallback, useEffect, useId, useRef, useState, type PointerEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { cn } from '@/lib/utils'

const openers = new Map<HTMLElement, (open: boolean) => void>()

function focusDelegation() {
  const change = (event: FocusEvent) => {
    const control = (event.target as HTMLElement | null)?.closest('button, a, [tabindex], [role="tab"]')
    const trigger = control?.querySelector<HTMLElement>('[data-slot="tooltip-text"]')
    const open = trigger && openers.get(trigger)
    open?.(event.type === 'focusin')
  }
  document.addEventListener('focusin', change, true)
  document.addEventListener('focusout', change, true)
}

if (typeof document !== 'undefined') focusDelegation()

export function TooltipText({ text, children, className, focusable = false }: { text: string; children?: ReactNode; className?: string; focusable?: boolean }) {
  const [open, setOpen] = useState(false)
  const [cut, setCut] = useState(false)
  const [position, setPosition] = useState({ left: 0, top: 0 })
  const trigger = useRef<HTMLSpanElement>(null)
  const suppress = useRef(false)
  const id = useId()
  const measured = () => {
    const el = trigger.current?.querySelector<HTMLElement>('[data-slot="tooltip-truncate"]')
    return Boolean(el && el.scrollWidth > el.clientWidth + 1)
  }
  const show = useCallback(() => {
    if (!measured()) return
    const rect = trigger.current?.getBoundingClientRect()
    if (rect) setPosition({ left: Math.max(8, Math.min(rect.left, window.innerWidth - 336)), top: rect.bottom + 4 })
    setOpen(true)
  }, [])
  const setTrigger = useCallback((node: HTMLSpanElement | null) => {
    trigger.current = node
    const el = node?.querySelector<HTMLElement>('[data-slot="tooltip-truncate"]')
    setCut(Boolean(focusable && el && el.scrollWidth > el.clientWidth + 1))
  }, [focusable])
  useEffect(() => {
    const node = trigger.current
    if (!node) return
    openers.set(node, (next) => { if (!next || measured()) setOpen(next) })
    return () => { openers.delete(node) }
  }, [])
  const isText = children == null || typeof children === 'string' || typeof children === 'number'
  return <>
    <span ref={setTrigger} data-slot="tooltip-text" aria-describedby={open ? id : undefined}
      className={cn('relative inline-flex min-w-0 max-w-full align-middle', className)}
      onMouseOverCapture={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) show() }} onMouseOutCapture={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setOpen(false) }}
      onPointerDownCapture={(event: PointerEvent<HTMLSpanElement>) => {
        if (event.pointerType !== 'touch' || !measured()) return
        if (open) {
          setOpen(false)
          suppress.current = false
          return
        }
        event.preventDefault()
        event.stopPropagation()
        suppress.current = true
        show()
      }}
      onClickCapture={(event) => {
        if (!suppress.current) return
        suppress.current = false
        event.preventDefault()
        event.stopPropagation()
      }}>{isText ? <span data-slot="tooltip-truncate" tabIndex={focusable && cut ? 0 : undefined} className={cn('block w-full truncate', focusable && cut && 'focus-visible:outline-2 focus-visible:outline-ring')}>{children ?? text}</span> : children}</span>
    {open && createPortal(<span id={id} role="tooltip" className="fixed z-50 max-w-xs rounded-md border border-border bg-popover px-2.5 py-1.5 text-xs text-popover-foreground break-words shadow-xs" style={{ left: position.left, top: position.top }}>{text}</span>, document.body)}
  </>
}
