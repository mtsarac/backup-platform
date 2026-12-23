import type { ReactNode } from 'react'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { StatusBadge } from '@/components/ui/status-badge'
import { TextInput } from '@/components/ui/text-input'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { isForbidden } from '@/lib/api/client'
import { describeFailure, platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { downloadAttemptsListConfig } from './download-attempts-config'
import { useDownloadAttempts } from './hooks'
import type { DownloadAttemptScope, DownloadAttemptView } from './types'

export function DownloadAttemptsList({ scope, tenantFilter }: { scope: DownloadAttemptScope; tenantFilter?: ReactNode }) {
  useLanguage()
  const platform = scope.route === 'platform'
  const state = useListState(downloadAttemptsListConfig)
  const query = useDownloadAttempts(scope, toServerQuery(state))

  const columns: Column<DownloadAttemptView>[] = [
    ...(platform ? [{ key: 'tenant', header: tx('Tenant'), sortable: true, render: (attempt: DownloadAttemptView) => attempt.tenantName || attempt.tenantId }] : []),
    { key: 'artifact', header: tx('Yedek dosyası'), sortable: true, card: 'title', render: attempt => attempt.artifactName || attempt.artifactId },
    { key: 'share', header: tx('Paylaşım'), render: attempt => attempt.shareId ? <span title={attempt.shareId}>#{attempt.shareId.slice(0, 8)}</span> : '-' },
    { key: 'user', header: tx('Kullanıcı'), sortable: true, render: attempt => attempt.initiatingUserDisplayName || attempt.initiatingUserId },
    { key: 'startedAt', header: tx('Başlangıç'), sortable: true, render: attempt => formatDateTime(attempt.startedAtUtc) },
    { key: 'endedAt', header: tx('Bitiş'), sortable: true, render: attempt => (attempt.endedAtUtc ? formatDateTime(attempt.endedAtUtc) : '-') },
    { key: 'result', header: tx('Sonuç'), sortable: true, card: 'status', render: attempt => <StatusBadge domain="downloadAttempt" status={attempt.result} /> },
    { key: 'bytes', header: tx('Aktarılan veri'), sortable: true, render: attempt => formatBytes(attempt.bytesTransferred) },
    {
      key: 'failureReason',
      header: tx('Hata / Red gerekçesi'),
      wrap: true,
      render: attempt => attempt.failureReason ? <span className="block min-w-48 text-destructive">{describeFailure(attempt.failureReason).what}</span> : '-',
    },
  ]
  const details = (attempt: DownloadAttemptView) => {
    if (!attempt.failureReason) return []
    const failure = describeFailure(attempt.failureReason)
    return failure.technical.length ? failure.technical : [{ label: tx('Sunucu mesajı'), value: attempt.failureReason }]
  }

  const resultNames: Record<string, string> = { all: tx('Tümü'), Completed: tx('Tamamlandı'), Failed: tx('Başarısız'), Cancelled: tx('İptal edildi'), Refused: tx('Reddedildi') }
  const resultFacet: DataTableFacet = { key: 'result', label: tx('Sonuç'), value: state.filters.result, onChange: value => state.setFilter('result', value), options: Object.entries(resultNames).map(([value, label]) => ({ value: value === 'all' ? '' : value, label })) }
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('İndirme girişimi ara'), placeholder: tx('Yedek dosyası, kullanıcı veya sonuç') },
    facets: [resultFacet],
    extra: platform ? <>
      {tenantFilter}
      <Field label={tx('Paylaşım')}>{control => <TextInput {...control} aria-label={tx('Paylaşım ID')} value={state.filters.shareId} onChange={event => state.setFilter('shareId', event.target.value)} />}</Field>
      <Field label={tx('Yedek dosyası')}>{control => <TextInput {...control} aria-label={tx('Yedek dosyası ID')} value={state.filters.artifactId} onChange={event => state.setFilter('artifactId', event.target.value)} />}</Field>
      <Field label={tx('Kullanıcı')}>{control => <TextInput {...control} aria-label={tx('Kullanıcı ID')} value={state.filters.userId} onChange={event => state.setFilter('userId', event.target.value)} />}</Field>
    </> : undefined,
    active: state.filtering,
    onClear: state.filtering ? state.clear : undefined,
  }
  if (isForbidden(query.error)) return <AccessDenied what={platformOnlyMessage()} />
  const empty = query.data?.totalCount === 0 && !state.filtering
  return <DataTable caption={tx('İndirme girişimleri')} rows={query.data?.items ?? []} columns={columns} keyExtractor={attempt => attempt.id} sort={sortProps(state)} details={details}
    toolbar={query.data && (query.data.items.length > 0 || state.filtering || tenantFilter) ? toolbar : undefined}
    isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
    emptyMessage={empty ? tx('Henüz indirme girişimi kaydı yok.') : tx('Aramanızla eşleşen indirme girişimi yok.')}
    emptyAction={empty ? <Button onClick={() => void query.refetch()}>{tx('Yenile')}</Button> : undefined}
    onClearFilters={state.filtering ? state.clear : undefined}
    pagination={query.data ? { page: state.page, pageSize: state.pageSize, totalCount: query.data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: tx('İndirme girişimi sayfaları') } : undefined} />
}
