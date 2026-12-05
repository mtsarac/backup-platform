import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Circle, Clock, LoaderCircle, OctagonAlert, type LucideIcon } from 'lucide-react'
import { useLanguage } from '@/lib/i18n'
import { levelLabel, statusMeta, type StatusDomain, type StatusLevel } from '@/lib/status'
import { cn } from '@/lib/utils'

export type StatusBadgeVariant = 'success' | 'warning' | 'error' | 'running' | 'pending' | 'neutral'

const variants: Record<StatusBadgeVariant, { icon: LucideIcon; className: string }> = {
  success: { icon: CheckCircle2, className: 'bg-success-subtle text-success' },
  warning: { icon: AlertTriangle, className: 'bg-warning-subtle text-warning' },
  error: { icon: OctagonAlert, className: 'bg-error-subtle text-error' },
  running: { icon: LoaderCircle, className: 'bg-accent text-accent-foreground' },
  pending: { icon: Clock, className: 'bg-neutral-subtle text-muted-foreground' },
  neutral: { icon: Circle, className: 'bg-neutral-subtle text-muted-foreground' },
}

const levelVariant: Record<StatusLevel, StatusBadgeVariant> = { safe: 'success', attention: 'warning', urgent: 'error', running: 'running', pending: 'pending', info: 'neutral', neutral: 'neutral' }

type Props = { className?: string } & (
  | { variant: StatusBadgeVariant; children: ReactNode; status?: undefined; domain?: undefined }
  | { status: string; domain?: StatusDomain; children?: ReactNode; variant?: undefined }
)

export function StatusBadge({ className, ...props }: Props) {
  useLanguage()
  const meta = props.variant === undefined ? statusMeta(props.domain ?? 'general', props.status) : undefined
  const variant = props.variant ?? levelVariant[meta!.level]
  const label = props.children ?? meta?.label ?? levelLabel(meta!.level)
  const { icon: Icon, className: tone } = variants[variant]
  return <span data-variant={variant} className={cn('inline-flex max-w-full items-center gap-1.5 rounded-full px-2 py-0.5 text-sm font-medium', tone, className)}>
    <Icon aria-hidden="true" className="size-3.5 shrink-0" />
    <span className="min-w-0 break-words">{label}</span>
  </span>
}
