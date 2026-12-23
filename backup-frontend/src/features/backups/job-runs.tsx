import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import { toHistoryEntries, type HistoryEntry } from '@/features/backups/history'
import { useBackups } from '@/features/backups/hooks'
import { runStatuses } from '@/features/backups/presentation'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { formatBytes, formatDateTime, formatDuration } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel } from '@/lib/status'

const listConfig = {
  search: true,
  pageKey: 'page',
  filters: { status: runStatuses },
  sort: { first: { createdAt: 'desc', status: 'asc', size: 'asc', duration: 'asc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

export function JobRuns({ jobId }: { jobId: string }) {
  useLanguage()
  const { tenantId } = useTenant()
  const state = useListState(listConfig)
  const runs = useBackups({ ...toServerQuery(state), jobId })
  const entries = toHistoryEntries(runs.data?.items ?? [], [], () => undefined, () => undefined)
  const totalCount = runs.data?.totalCount ?? 0
  const columns: Column<HistoryEntry>[] = [
    { key: 'createdAt', sortable: true, card: 'title', header: tx('Tarih'), render: entry => <Link className={linkClass} to={`/tenants/${tenantId}/backup-runs/${entry.id}`}>{formatDateTime(entry.at)}</Link> },
    { key: 'status', sortable: true, card: 'status', header: tx('Durum'), render: entry => <StatusBadge status={entry.status} /> },
    { key: 'size', sortable: true, numeric: true, header: tx('Boyut'), render: entry => entry.sizeBytes === null ? '-' : formatBytes(entry.sizeBytes) },
    { key: 'duration', sortable: true, numeric: true, header: tx('Süre'), render: entry => formatDuration(entry.startedAt, entry.completedAt) },
  ]
  return <Section card flush title={tx('Yedekleme denemeleri')}>
    <DataTable rows={entries} columns={columns} keyExtractor={entry => entry.key} caption={tx('Yedekleme denemeleri')} sort={sortProps(state)}
      toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('Ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }, facets: [{ key: 'status', label: tx('Durum'), value: state.filters.status, onChange: value => state.setFilter('status', value), options: [{ value: '', label: tx('Tüm durumlar') }, ...runStatuses.map(value => ({ value, label: statusLabel('general', value) }))] }], active: state.filtering, onClear: state.clear }}
      filtering={state.filtering} onClearFilters={state.filtering ? state.clear : undefined}
      isPending={runs.isPending} error={runs.error} onRetry={() => void runs.refetch()}
      emptyMessage={totalCount ? pastLastPageMessage() : state.filtering ? tx('Bu filtrelere uygun yedekleme denemesi bulunamadı.') : tx('Bu iş için henüz yedekleme kaydı yok.')}
      pagination={{ page: state.page, pageSize: state.pageSize, totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: runs.isFetching, label: tx('Yedekleme sayfaları') }} />
  </Section>
}
