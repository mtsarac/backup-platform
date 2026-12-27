import { type components } from '@/lib/api/generated'
import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { toServerQuery } from '@/features/lists/server-list-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { SkippedFilesBadge } from '@/features/backups/skipped-files'
import { hasStatusLabel, statusLabel } from '@/lib/status'
import { useJobHistory } from './hooks'
import { backupTypeOrder } from './types'

const outcomes = ['SkippedOverlap', 'MissedGraceExpired', 'MissedSuperseded', 'JobDisabled', 'AdmissionDenied', 'SkippedNoChain'] as const
const runResults = ['Pending', 'Leased', 'Running', 'Paused', 'RetryPending', 'CancellationRequested', 'Succeeded', 'Failed', 'Cancelled', 'AgentLost'] as const
const resultOptions = [...runResults, ...outcomes] as const
const listConfig = {
  search: false,
  filters: { type: backupTypeOrder, result: resultOptions },
  pageSize: 4,
  pageSizes: [4, 10, 25] as const,
  sort: { first: { at: 'desc', backupType: 'asc', result: 'asc' }, default: { key: 'at', dir: 'desc' } },
} as const

type HistoryRow = components['schemas']['BackupJobHistoryItem']

export function JobHistory({ jobId }: { jobId: string }) {
  useLanguage()
  const { tenantId } = useTenant()
  const state = useListState(listConfig)
  const query = useJobHistory(jobId, toServerQuery(state))
  const rows = query.data?.items ?? []
  const totalCount = query.data?.totalCount ?? 0
  const columns: Column<HistoryRow>[] = [
    { key: 'at', sortable: true, card: 'title', header: tx('Tarih'), render: row => row.runId
      ? <Link className={linkClass} to={`/tenants/${tenantId}/backup-runs/${row.runId}`}>{formatDateTime(row.at)}</Link>
      : formatDateTime(row.at) },
    { key: 'backupType', sortable: true, header: tx('Tür'), render: row => statusLabel('backupType', row.backupType) },
    { key: 'result', sortable: true, width: 'w-72', card: 'status', header: tx('Sonuç'), render: row => <span className="block space-y-1">
      <span className="inline-flex flex-wrap items-center gap-1"><StatusBadge status={row.result} domain={row.isRun ? 'general' : 'occurrenceOutcome'} /><SkippedFilesBadge skipped={row.skippedFiles} /></span>
      <span className="block text-xs text-muted-foreground">{row.isRun ? tx('Yedekleme') : tx('Atlanan zamanlama')}</span>
    </span> },
    { key: 'size', sortable: false, numeric: true, header: tx('Boyut'), render: row => formatBytes(row.sizeBytes) },
    { key: 'description', sortable: false, wrap: true, width: '44%', header: tx('Açıklama'), render: row => row.reasonCode
      ? !row.isRun && hasStatusLabel('occurrenceReason', row.reasonCode)
        ? statusLabel('occurrenceReason', row.reasonCode)
        : failureMessage(row.reasonCode)
      : '-' },
  ]
  return <Section flush title={tx('Yedekleme geçmişi')}>
    <DataTable exception="no-search-single-job" rows={rows} columns={columns} keyExtractor={row => `${row.isRun ? 'run' : 'occurrence'}/${row.id}`} caption={tx('Yedekleme geçmişi')} sort={sortProps(state)}
      toolbar={{ facets: [
        { key: 'type', label: tx('Tür'), value: state.filters.type, onChange: value => state.setFilter('type', value), options: [{ value: '', label: tx('Tüm türler') }, ...backupTypeOrder.map(value => ({ value, label: statusLabel('backupType', value) }))] },
        { key: 'result', label: tx('Sonuç'), value: state.filters.result, onChange: value => state.setFilter('result', value), options: [{ value: '', label: tx('Tüm sonuçlar') }, ...resultOptions.map(value => ({ value, label: statusLabel((runResults as readonly string[]).includes(value) ? 'general' : 'occurrenceOutcome', value) }))] },
      ], active: state.filtering, onClear: state.clear }}
      filtering={state.filtering} onClearFilters={state.filtering ? state.clear : undefined}
      isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
      emptyMessage={state.filtering ? tx('Bu filtrelere uygun kayıt bulunamadı.') : tx('Bu iş için henüz yedekleme kaydı yok.')}
      pagination={{ page: state.page, pageSize: state.pageSize, totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: tx('Geçmiş sayfaları') }} />
  </Section>
}

