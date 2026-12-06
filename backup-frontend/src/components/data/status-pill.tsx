import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Circle, Clock, Info, LoaderCircle, OctagonAlert, type LucideIcon } from 'lucide-react'
import { useLanguage } from '@/lib/i18n'
import { levelLabel, statusMeta, type StatusDomain, type StatusLevel } from '@/lib/status'
import { cn } from '@/lib/utils'

const levels: Record<StatusLevel, { icon: LucideIcon; className: string }> = {
  safe: { icon: CheckCircle2, className: 'in-data-[slot=page-meta]:bg-success-subtle text-success' },
  attention: { icon: AlertTriangle, className: 'in-data-[slot=page-meta]:bg-warning-subtle text-warning' },
  urgent: { icon: OctagonAlert, className: 'in-data-[slot=page-meta]:bg-error-subtle text-error' },
  running: { icon: LoaderCircle, className: 'in-data-[slot=page-meta]:bg-accent text-primary' },
  pending: { icon: Clock, className: 'in-data-[slot=page-meta]:bg-neutral-subtle text-muted-foreground' },
  info: { icon: Info, className: 'in-data-[slot=page-meta]:bg-neutral-subtle text-neutral' },
  neutral: { icon: Circle, className: 'in-data-[slot=page-meta]:bg-neutral-subtle text-muted-foreground' },
}

type Props = { className?: string } & (
  | { status: string; domain?: StatusDomain; level?: undefined; children?: undefined }
  | { level: StatusLevel; children?: ReactNode; status?: undefined; domain?: undefined }
)

/**
 * Every status is colour + icon + text, so it reads without colour. Plain in tables and lists; a tinted pill only in a page header's meta row. Look a status up in the dictionary (`status`, optionally in a
 * `domain`), or give a `level` with the text of a computed state; a bare level says its own word ("Güvende", "Dikkat", "Acil").
 */
export function StatusPill({ status, domain = 'general', level, children, className }: Props) {
  useLanguage()
  const meta = level ? { level, label: undefined } : statusMeta(domain, status)
  const { icon: Icon, className: tone } = levels[meta.level]
  return <span className={cn('inline-flex max-w-full items-center gap-1.5 rounded-full text-sm font-medium in-data-[slot=page-meta]:px-2 in-data-[slot=page-meta]:py-0.5', tone, className)}>
    <Icon aria-hidden="true" className="size-3.5 shrink-0" />
    {children ?? meta.label ?? levelLabel(meta.level)}
  </span>
}
