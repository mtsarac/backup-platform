import { cn } from '@/lib/utils'
import { progressFill } from './progress-tone'


interface ProgressBarProps {
  label: string
  value?: number | null
  reserved?: number
  now?: number
  valueText?: string
  tone?: keyof typeof progressFill
  className?: string
}

const clamp = (percent: number) => Math.min(100, Math.max(0, percent))

export function ProgressBar({ label, value, reserved, now, valueText, tone = 'primary', className }: ProgressBarProps) {
  const announced = now ?? value ?? undefined
  return (
    <div
      role="progressbar"
      aria-label={label}
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={announced}
      aria-valuetext={valueText}
      className={cn('flex h-2 w-full overflow-hidden rounded-sm bg-border', className)}
    >
      {value != null && <div className={cn('h-full transition-all', progressFill[tone])} style={{ width: `${clamp(value)}%` }} />}
      {reserved != null && <div className={cn('h-full opacity-45 transition-all', progressFill[tone])} style={{ width: `${clamp(reserved)}%` }} />}
    </div>
  )
}
