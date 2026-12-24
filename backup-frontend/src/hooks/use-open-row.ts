import { useEffect, useRef, useState } from 'react'

export function useOpenRow<T extends string>(initial: T | null = null) {
  const [open, setOpen] = useState<T | null>(initial)
  const [dirty, setDirty] = useState(false)
  const [discarding, setDiscarding] = useState(false)
  const openers = useRef(new Map<T, HTMLElement | null>())
  const last = useRef<T | null>(initial)
  useEffect(() => {
    if (!open && last.current) openers.current.get(last.current)?.focus()
    last.current = open
  }, [open])
  const close = () => {
    setDiscarding(false)
    setDirty(false)
    setOpen(null)
  }
  return {
    open,
    dirty,
    setDirty,
    discarding,
    keep: () => setDiscarding(false),
    close,
    cancel: () => dirty ? setDiscarding(true) : close(),
    show: (name: T) => setOpen(name),
    opener: (name: T) => (node: HTMLElement | null) => { openers.current.set(name, node) },
  }
}
