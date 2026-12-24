import { useEffect, useId, useRef, useState, type PointerEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { cn } from '@/lib/utils'

export function TooltipText({ text, children, className }: { text: string; children?: ReactNode; className?: string }) {
  const [open, setOpen] = useState(false)
  const [position, setPosition] = useState({ left: 0, top: 0 })
  const trigger = useRef<HTMLSpanElement>(null)
  const touch = useRef(false)
  const id = useId()
  const show = () => {
    const rect = trigger.current?.getBoundingClientRect()
    if (rect) setPosition({ left: Math.max(8, Math.min(rect.left, window.innerWidth - 336)), top: rect.bottom + 4 })
    setOpen(true)
  }
  useEffect(() => {
    const control = trigger.current?.closest('button, a, [tabindex]')
    if (!control) return
    const hide = () => setOpen(false)
    control.addEventListener('focus', show)
    control.addEventListener('blur', hide)
    return () => {
      control.removeEventListener('focus', show)
      control.removeEventListener('blur', hide)
    }
  }, [])
  useEffect(() => {
    if (!open) return
    const close = (event: globalThis.PointerEvent) => {
      if (!trigger.current?.contains(event.target as Node)) setOpen(false)
    }
    const key = (event: KeyboardEvent) => { if (event.key === 'Escape') setOpen(false) }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    return () => {
      document.removeEventListener('pointerdown', close)
      document.removeEventListener('keydown', key)
    }
  }, [open])
  useEffect(() => {
    const stopTouchClick = (event: MouseEvent) => {
      if (!touch.current) return
      touch.current = false
      if (trigger.current?.contains(event.target as Node)) {
        event.preventDefault()
        event.stopPropagation()
      }
    }
    document.addEventListener('click', stopTouchClick, true)
    return () => document.removeEventListener('click', stopTouchClick, true)
  }, [])
  const isText = children == null || typeof children === 'string' || typeof children === 'number'
  return <>
    <span ref={trigger} data-slot="tooltip-text" aria-describedby={open ? id : undefined}
      className={cn('relative inline-flex min-w-0 max-w-full align-middle rounded-sm', className)}
      onMouseEnter={show} onMouseLeave={() => setOpen(false)}
      onPointerDown={(event: PointerEvent<HTMLSpanElement>) => {
        if (event.pointerType === 'touch') {
          event.preventDefault()
          event.stopPropagation()
          touch.current = true
          setOpen(current => !current)
        }
      }}>{isText ? <span className="block truncate">{children ?? text}</span> : children}</span>
    {open && createPortal(<span id={id} role="tooltip" className="fixed z-50 max-w-xs rounded-md border border-border bg-popover px-2.5 py-1.5 text-xs text-popover-foreground break-words shadow-xs" style={{ left: position.left, top: position.top }}>{text}</span>, document.body)}
  </>
}
