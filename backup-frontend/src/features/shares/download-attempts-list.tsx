import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Field } from '@/components/ui/field'
import { ErrorNotice } from '@/components/ui/notice'
import { StatusBadge } from '@/components/ui/status-badge'
import { TextInput } from '@/components/ui/text-input'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { describeFailure, platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { downloadAttemptsListConfig } from './download-attempts-config'
import { useDownloadAttempts } from './hooks'
import type { DownloadAttemptScope, DownloadAttemptView } from './types'

/** The download history: searched, filtered, sorted and paged by the server. The platform history also filters by share, backup file and user id. */
export function DownloadAttemptsList({ scope }: { scope: DownloadAttemptScope }) {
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
      render: attempt => {
        if (!attempt.failureReason) return '-'
        const failure = describeFailure(attempt.failureReason)
        return <ErrorNotice {...failure} technical={failure.technical.length ? failure.technical : [{ label: tx('Sunucu mesajı'), value: attempt.failureReason }]} />
      },
    },
  ]

  const resultNames: Record<string, string> = { all: tx('Tümü'), Completed: tx('Tamamlandı'), Failed: tx('Başarısız'), Cancelled: tx('İptal edildi'), Refused: tx('Reddedildi') }
  return <QueryState forbiddenMessage={platform ? platformOnlyMessage : undefined} isPending={query.isPending} error={query.error}>
    {query.data && <div className="space-y-4">
      <ListToolbar state={state} label={tx('İndirme girişimi filtreleri')} total={query.data.totalCount} search={{ label: tx('İndirme girişimi ara'), placeholder: tx('Yedek dosyası, kullanıcı veya sonuç') }}>
        <Field label={tx('Sonuç')}>{control =>
          <Select value={state.filters.result || 'all'} onValueChange={value => state.setFilter('result', value === 'all' ? '' : value ?? '')}>
            <SelectTrigger {...control}><SelectValue>{(value: string) => resultNames[value]}</SelectValue></SelectTrigger>
            <SelectContent>{Object.entries(resultNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
          </Select>}
        </Field>
        {platform && <>
          <Field label={tx('Paylaşım')}>{control => <TextInput {...control} aria-label={tx('Paylaşım ID')} value={state.filters.shareId} onChange={event => state.setFilter('shareId', event.target.value)} />}</Field>
          <Field label={tx('Yedek dosyası')}>{control => <TextInput {...control} aria-label={tx('Yedek dosyası ID')} value={state.filters.artifactId} onChange={event => state.setFilter('artifactId', event.target.value)} />}</Field>
          <Field label={tx('Kullanıcı')}>{control => <TextInput {...control} aria-label={tx('Kullanıcı ID')} value={state.filters.userId} onChange={event => state.setFilter('userId', event.target.value)} />}</Field>
        </>}
      </ListToolbar>
      <DataTable caption={tx('İndirme girişimleri')} rows={query.data.items} columns={columns} keyExtractor={attempt => attempt.id} sort={sortProps(state)}
        emptyMessage={query.data.totalCount === 0 && !state.filtering ? tx('Henüz indirme girişimi kaydı yok.') : tx('Aramanızla eşleşen indirme girişimi yok.')}
        emptyAction={query.data.totalCount === 0 && !state.filtering ? <Button onClick={() => void query.refetch()}>{tx('Yenile')}</Button> : undefined}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={{ page: state.page, pageSize: state.pageSize, totalCount: query.data.totalCount, onPageChange: state.setPage, disabled: query.isFetching, label: tx('İndirme girişimi sayfaları') }} />
    </div>}
  </QueryState>
}
