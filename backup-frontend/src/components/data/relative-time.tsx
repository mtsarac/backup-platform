import { useSyncExternalStore } from 'react'
import { useLanguage } from '@/lib/i18n'
import { formatDateTime, formatRelativeTime } from '@/lib/format'

const TICK_INTERVAL_MS = 15_000
const listeners = new Set<() => void>()
let nowMs = Date.now()
let timer: ReturnType<typeof setInterval> | null = null

function subscribe(listener: () => void) {
  listeners.add(listener)
  if (timer === null) {
    nowMs = Date.now()
    timer = setInterval(() => {
      nowMs = Date.now()
      for (const notify of listeners) notify()
    }, TICK_INTERVAL_MS)
  }
  return () => {
    listeners.delete(listener)
    if (listeners.size === 0 && timer !== null) {
      clearInterval(timer)
      timer = null
    }
  }
}

function getNowMs() {
  return timer === null ? Date.now() : nowMs
}

export function RelativeTime({ value }: { value: string | null | undefined }) {
  useLanguage()
  const now = useSyncExternalStore(subscribe, getNowMs, getNowMs)
  if (!value) return <span>-</span>
  const text = formatRelativeTime(value, new Date(now))
  if (text === '-') return <span>-</span>
  return <time dateTime={value} title={formatDateTime(value)}>{text}</time>
}
