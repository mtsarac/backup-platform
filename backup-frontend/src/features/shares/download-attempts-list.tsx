import type { ReactNode } from 'react'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { StatusBadge } from '@/components/ui/status-badge'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { isForbidden } from '@/lib/api/client'
import { describeFailure, platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { downloadAttemptsListConfig } from './download-attempts-config'
import { useDownloadAttempts } from './hooks'
import type { DownloadAttemptScope, DownloadAttemptView } from './types'

function Refusal({ reason }: { reason: string }) {
  const { what, action } = describeFailure(reason)
  return <span><span className="text-destructive">{what}</span>{action && <span className="block text-muted-foreground">{action}</span>}</span>
}

export function DownloadAttemptsList({ scope, tenantFilter }: { scope: DownloadAttemptScope; tenantFilter?: ReactNode }) {
  useLanguage()
  const platform = scope.route === 'platform'
  const state = useListState(downloadAttemptsListConfig)
  const query = useDownloadAttempts(scope, toServerQuery(state))

  const columns: Column<DownloadAttemptView>[] = [
    { key: 'startedAt', header: tx('Tarih'), sortable: true, width: 'w-40', render: attempt => formatDateTime(attempt.startedAtUtc) },
    ...(platform ? [{ key: 'tenant', header: tx('Çalışma alanı'), sortable: true, wrap: true, render: (attempt: DownloadAttemptView) => attempt.tenantName || attempt.tenantId }] : []),
    { key: 'artifact', header: tx('Yedek dosyası'), sortable: true, card: 'title', wrap: true, render: attempt => attempt.artifactName || attempt.artifactId },
    { key: 'user', header: tx('Kullanıcı'), sortable: true, wrap: true, render: attempt => attempt.initiatingUserDisplayName || attempt.initiatingUserId },
    { key: 'result', header: tx('Sonuç'), sortable: true, wrap: true, card: 'status', width: 'w-[30%]', render: attempt => <div className="flex flex-wrap items-center gap-2">
      <StatusBadge domain="downloadAttempt" status={attempt.result} />
      {attempt.failureReason && <Refusal reason={attempt.failureReason} />}
    </div> },
    { key: 'share', header: tx('Paylaşım'), hiddenByDefault: true, render: attempt => attempt.shareId ? <span title={attempt.shareId}>#{attempt.shareId.slice(0, 8)}</span> : '-' },
    { key: 'endedAt', header: tx('Bitiş'), sortable: true, hiddenByDefault: true, wrap: true, render: attempt => (attempt.endedAtUtc ? formatDateTime(attempt.endedAtUtc) : '-') },
    { key: 'bytes', header: tx('Aktarılan veri'), sortable: true, hiddenByDefault: true, render: attempt => formatBytes(attempt.bytesTransferred) },
  ]
  const details = (attempt: DownloadAttemptView) => {
    if (!attempt.failureReason) return []
    const failure = describeFailure(attempt.failureReason)
    return failure.technical.length ? failure.technical : [{ label: tx('Sunucu mesajı'), value: attempt.failureReason }]
  }

  const resultNames: Record<string, string> = { all: tx('Tümü'), Completed: tx('Tamamlandı'), Failed: tx('Başarısız'), Cancelled: tx('İptal edildi'), Refused: tx('Reddedildi') }
  const resultFacet: DataTableFacet = { key: 'result', label: tx('Sonuç'), value: state.filters.result, onChange: value => state.setFilter('result', value), options: Object.entries(resultNames).map(([value, label]) => ({ value: value === 'all' ? '' : value, label })) }
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('İndirme girişimi ara'), placeholder: tx('Paylaşım, dosya, kullanıcı') },
    facets: [resultFacet],
    extra: <>
      {tenantFilter}
      {(state.filters.shareId || state.filters.artifactId || state.filters.userId) && <span className="text-sm text-muted-foreground">{tx('Bağlantıdan gelen paylaşım, dosya veya kullanıcı filtresi uygulanıyor.')}</span>}
    </>,
    active: state.filtering,
    onClear: state.filtering ? state.clear : undefined,
  }
  if (isForbidden(query.error)) return <AccessDenied what={platformOnlyMessage()} />
  const empty = query.data?.totalCount === 0 && !state.filtering
  return <DataTable caption={tx('İndirme girişimleri')} rows={query.data?.items ?? []} columns={columns} keyExtractor={attempt => attempt.id} sort={sortProps(state)} details={details} rowActionsLabel={attempt => attempt.artifactName || attempt.artifactId}
    toolbar={query.data && (query.data.items.length > 0 || state.filtering || tenantFilter) ? toolbar : undefined}
    isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
    emptyMessage={empty ? tx('Henüz indirme girişimi kaydı yok.') : tx('Aramanızla eşleşen indirme girişimi yok.')}
    emptyAction={empty ? <Button onClick={() => void query.refetch()}>{tx('Yenile')}</Button> : undefined}
    onClearFilters={state.filtering ? state.clear : undefined}
    pagination={query.data ? { page: state.page, pageSize: state.pageSize, totalCount: query.data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: tx('İndirme girişimi sayfaları') } : undefined} />
}
