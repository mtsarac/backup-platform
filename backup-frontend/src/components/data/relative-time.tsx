import { useLanguage } from '@/lib/i18n'
import { formatDateTime, formatRelativeTime } from '@/lib/format'

export function RelativeTime({ value }: { value: string | null | undefined }) {
  useLanguage()
  if (!value) return <span>-</span>
  const text = formatRelativeTime(value)
  if (text === '-') return <span>-</span>
  return <time dateTime={value} title={formatDateTime(value)}>{text}</time>
}
