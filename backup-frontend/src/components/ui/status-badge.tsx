import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Circle, Clock, LoaderCircle, OctagonAlert, type LucideIcon } from 'lucide-react'
import { useLanguage } from '@/lib/i18n'
import { levelLabel, levelVariant, statusMeta, type StatusDomain, type StatusLevel, type StatusVariant } from '@/lib/status'
import { cn } from '@/lib/utils'

export type StatusBadgeVariant = StatusVariant

const variants: Record<StatusVariant, { icon: LucideIcon; className: string }> = {
  success: { icon: CheckCircle2, className: 'bg-success-subtle text-success' },
  warning: { icon: AlertTriangle, className: 'bg-warning-subtle text-warning' },
  error: { icon: OctagonAlert, className: 'bg-error-subtle text-error' },
  running: { icon: LoaderCircle, className: 'bg-accent text-accent-foreground' },
  pending: { icon: Clock, className: 'bg-neutral-subtle text-muted-foreground' },
  neutral: { icon: Circle, className: 'bg-neutral-subtle text-muted-foreground' },
}

type Props = { className?: string } & (
  | { variant: StatusVariant; children: ReactNode; status?: undefined; domain?: undefined; level?: undefined }
  | { level: StatusLevel; children?: ReactNode; status?: undefined; domain?: undefined; variant?: undefined }
  | { status: string; domain?: StatusDomain; children?: ReactNode; variant?: undefined; level?: undefined }
)

export function StatusBadge({ className, ...props }: Props) {
  useLanguage()
  const level = 'level' in props ? props.level : undefined
  const meta = props.variant === undefined && level === undefined ? statusMeta(props.domain ?? 'general', props.status ?? '') : undefined
  const variant = props.variant ?? (level !== undefined ? levelVariant[level] : levelVariant[meta!.level])
  const label = props.children ?? meta?.label ?? levelLabel(level ?? meta!.level)
  const { icon: Icon, className: tone } = variants[variant]
  return <span data-variant={variant} className={cn('inline-flex max-w-full items-center gap-1.5 whitespace-nowrap rounded-full px-2 py-0.5 text-sm font-medium', tone, className)}>
    <Icon aria-hidden="true" className="size-3.5 shrink-0" />
    <span className="min-w-0">{label}</span>
  </span>
}
