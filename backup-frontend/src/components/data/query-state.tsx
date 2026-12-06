import { tx, useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import type { ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { AccessDenied } from '@/components/auth/access-denied'
import { Link } from 'react-router-dom'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Skeleton } from '@/components/ui/skeleton'
import { isForbidden, isNotFound, type ApiError } from '@/lib/api/client'
import { linkClass } from '@/components/ui/form-styles'

type EmptyProps = { empty?: undefined; emptyState?: undefined } | {
  empty: boolean
  emptyState: ReactNode
}

export function QueryState({ isPending, error, empty, emptyState, onRetry, forbiddenMessage, notFound, children }: {
  isPending: boolean; error: unknown; onRetry?: () => void; forbiddenMessage?: (error: ApiError) => string; notFound?: { backTo: string; backLabel: string; title?: string }; children?: ReactNode
} & EmptyProps) {
  useLanguage()
  const client = useQueryClient()
  if (isPending) return <Card role="status" aria-label={tx("Yükleniyor")} className="space-y-3 p-5">
    <Skeleton className="h-5 w-1/3" /><Skeleton className="h-4 w-full" /><Skeleton className="h-4 w-4/5" /><span className="sr-only">{tx("Yükleniyor…")}</span>
  </Card>
  if (forbiddenMessage && isForbidden(error)) return <AccessDenied what={forbiddenMessage(error)} />
  if (notFound && isNotFound(error)) return <Notice tone="warning" title={notFound.title ?? tx("Kayıt bulunamadı")} action={<Link className={linkClass} to={notFound.backTo}>{notFound.backLabel}</Link>}>{tx("Bu kayıt silinmiş olabilir ya da adres yanlış.")}</Notice>
  if (error) return <ErrorNotice title={tx("Veriler alınamadı")} error={error} onRetry={onRetry ?? (() => { void client.refetchQueries({ predicate: query => query.state.status === 'error' }) })} />
  if (empty) return <Card padding="none">{emptyState}</Card>
  return children
}
