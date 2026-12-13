import { useEffect, useRef, useState } from 'react'
import { TextInput } from '@/components/ui/text-input'

export const SEARCH_DEBOUNCE_MS = 300

export function SearchInput({ value, onCommit, label, placeholder, className }: { value: string; onCommit: (value: string) => void; label: string; placeholder?: string; className?: string }) {
  const [draft, setDraft] = useState(value)
  const [committed, setCommitted] = useState(value)
  const [seen, setSeen] = useState(value)
  const [resetVersion, setResetVersion] = useState(0)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  if (value !== seen) {
    setSeen(value)
    if (value !== committed) { setCommitted(value); setDraft(value); setResetVersion(version => version + 1) }
  }
  const commit = (next: string) => { clearTimeout(timer.current); timer.current = undefined; if (next !== committed) { setCommitted(next); onCommit(next) } }
  useEffect(() => { clearTimeout(timer.current) }, [resetVersion])
  useEffect(() => () => clearTimeout(timer.current), [])
  return <TextInput type="search" aria-label={label} placeholder={placeholder} value={draft} className={className}
    onChange={event => { const next = event.target.value; setDraft(next); clearTimeout(timer.current); timer.current = setTimeout(() => commit(next), SEARCH_DEBOUNCE_MS) }}
    onBlur={() => commit(draft)} onKeyDown={event => { if (event.key === 'Enter') commit(draft) }} />
}
