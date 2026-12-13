import { tx, useLanguage } from '@/lib/i18n'
import { Link, useLocation, useParams } from 'react-router-dom'
import { BackupDetailPage } from '@/pages/backups/backup-detail-page'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice } from '@/components/ui/notice'
import { useAgents } from '@/features/agents/hooks'
import { useBackupJobs } from '@/features/backup-jobs/hooks'
import { useBackups } from '@/features/backups/hooks'
import { dateFilterInstant, runStatuses } from '@/features/backups/presentation'
import { SizeAnomalyBadge, SizeAnomalyComparison } from '@/features/backups/size-anomaly'
import { backupFacts } from '@/features/artifacts/backup-facts'
import type { BackupRun } from '@/features/backups/types'
import { DateRangeFilter } from '@/features/lists/date-range-filter'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { isInvertedRange } from '@/features/lists/url-params'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { linkClass } from '@/components/ui/form-styles'
import { useTenant } from '@/features/tenancy/use-tenant'
import { formatBytes, formatDateTime, formatDuration } from '@/lib/format'
import { statusLabel } from '@/lib/status'

const listConfig = {
  search: true,
  filters: { status: runStatuses, jobId: 'text', agentId: 'text', from: 'date', to: 'date' },
  sort: { first: { createdAt: 'desc', startedAt: 'desc', status: 'asc', jobName: 'asc', size: 'asc', duration: 'asc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

export function BackupsPage() {
  useLanguage()
  const { tenantId } = useTenant()
  const state = useListState(listConfig)
  const { id } = useParams()
  const { search } = useLocation()
  const { from: fromDay, to: toDay, status, jobId, agentId } = state.filters
  const filters = { ...toServerQuery(state), from: dateFilterInstant(fromDay), to: dateFilterInstant(toDay, true) }
  const invalidDateRange = isInvertedRange(fromDay, toDay)
  const backups = useBackups(filters, { enabled: !invalidDateRange })
  const jobs = useBackupJobs({ includeArchived: true })
  const agents = useAgents(tenantId, true)
  const filtering = state.filtering
  const columns: Column<BackupRun>[] = [
    { key: 'jobName', sortable: true, card: 'title', header: tx('İş'), wrap: true, render: (run) => <Link aria-current={run.id === id ? 'page' : undefined} className={`font-medium ${linkClass}`} to={`/tenants/${tenantId}/backup-runs/${run.id}${search}`}>{run.jobName ?? jobs.data?.find((job) => job.id === run.jobId)?.name ?? tx('Yedekleme işi')}</Link> },
    { key: 'status', sortable: true, card: 'status', header: tx('Durum'), render: (run) => <div className="flex flex-col items-start gap-1"><StatusBadge status={run.status} /><SizeAnomalyBadge run={run} /><SizeAnomalyComparison run={run} /></div> },
    { key: 'size', sortable: true, header: tx('Yedek dosyası'), wrap: true, render: (run) => {
      if (run.status !== 'Succeeded') return '-'
      const artifact = [...run.attempts].reverse().flatMap((attempt) => attempt.artifacts)[0]
      if (!artifact) return '-'
      const verifiedCopies = backupFacts({ ...artifact, replication: artifact.replication ?? run.replication }).verifiedCopies
      const copiesText = verifiedCopies.count === undefined ? tx('Doğrulanmış kopya bilinmiyor') : tx('{0} doğrulanmış kopya', { '0': verifiedCopies.count })
      const deletion = artifact.state === 'DeletePending' ? tx('Silme bekliyor') : artifact.state === 'DeleteFailed' ? tx('Silme başarısız') : artifact.state === 'Deleted' ? tx('Silindi') : artifact.state === 'Unverified' ? tx('Doğrulanmadı') : null
      return <div><p>{formatBytes(artifact.sizeBytes)} · {copiesText}</p><p>{artifact.retentionExpiresAt ? tx('Saklama sonu: {0}', { '0': formatDateTime(artifact.retentionExpiresAt) }) : tx('Süre sınırı yok')}</p>{deletion && <p>{deletion}</p>}</div>
    } },
    { key: 'createdAt', sortable: true, header: tx('Oluşturulma'), render: (run) => <RelativeTime value={run.createdAt} /> },
    { key: 'startedAt', sortable: true, header: tx('Başlangıç'), render: (run) => <RelativeTime value={run.startedAt} /> },
    { key: 'duration', sortable: true, header: tx('Süre'), render: (run) => formatDuration(run.startedAt, run.completedAt) },
  ]
  const filterError = jobs.error ?? agents.error
  const jobLabel = (value: string) => {
    const job = jobs.data?.find((item) => item.id === value)
    return !job ? tx("Tüm işler") : job.archivedAt ? tx('{0} (kaldırıldı)', { '0': job.name }) : job.name
  }
  const agentLabel = (value: string) => {
    const agent = agents.data?.find((item) => item.agentId === value)
    return !agent ? tx("Tüm yedekleme bilgisayarları") : agent.hostName ?? tx('Adsız yedekleme bilgisayarı')
  }
  const statusFacet: DataTableFacet = { key: 'status', label: tx('Durum'), value: status, onChange: value => state.setFilter('status', value), options: [{ value: '', label: tx('Tüm durumlar') }, ...runStatuses.map(value => ({ value, label: statusLabel('general', value) }))] }
  const jobFacet: DataTableFacet = { key: 'jobId', label: tx('İş'), value: jobId, onChange: value => state.setFilter('jobId', value), options: [{ value: '', label: tx('Tüm işler') }, ...(jobs.data ?? []).map(job => ({ value: job.id, label: jobLabel(job.id) }))] }
  const agentFacet: DataTableFacet = { key: 'agentId', label: tx('Yedekleme bilgisayarı'), value: agentId, onChange: value => state.setFilter('agentId', value), options: [{ value: '', label: tx('Tüm yedekleme bilgisayarları') }, ...(agents.data ?? []).map(agent => ({ value: agent.agentId, label: agentLabel(agent.agentId) }))] }
  const dateRange = <DateRangeFilter from={fromDay} to={toDay} fromLabel={tx("Oluşturulma başlangıcı")} toLabel={tx("Oluşturulma sonu")} onChange={(which, value) => state.setFilter(which, value)} />

  return (
    <div className="space-y-6">
      <div className={id ? 'grid gap-4 md:grid-cols-[minmax(0,1fr)_minmax(0,2fr)]' : undefined}>
      <div className={`min-w-0 space-y-6 ${id ? 'hidden md:block' : ''}`}>
      {filterError && <ErrorNotice title={tx("Filtre seçenekleri yüklenemedi")} error={filterError} />}
      {invalidDateRange && <div className="flex flex-wrap gap-2">{dateRange}</div>}
      {!invalidDateRange && <>
        <DataTable rows={backups.data?.items ?? []} columns={id ? columns.filter((column) => column.key === 'jobName' || column.key === 'status') : columns} sort={sortProps(state)} toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('Ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }, facets: [statusFacet, jobFacet, agentFacet], extra: dateRange, active: filtering, onClear: state.clear }} keyExtractor={(run) => run.id} caption={tx('Yedeklemeler')} isPending={backups.isPending} error={backups.error} onRetry={() => void backups.refetch()} emptyMessage={backups.data?.totalCount ? pastLastPageMessage() : filtering ? tx("Bu filtrelere uygun yedekleme denemesi bulunamadı.") : tx("Henüz yedekleme denemesi yok. Bir yedekleme işi çalıştığında burada görünür.")} emptyAction={!filtering ? <Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-jobs`}>{tx("Yedekleme işlerine git")}</Link> : undefined} onClearFilters={filtering && backups.data?.totalCount === 0 ? state.clear : undefined} pagination={{ page: state.page, pageSize: state.pageSize, totalCount: backups.data?.totalCount ?? 0, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: backups.isFetching, label: tx("Yedekleme sayfaları") }} />
      </>}
      </div>
      {id && <section aria-label={tx('Yedekleme denemesi')} className="min-w-0"><BackupDetailPage /></section>}
      </div>
    </div>
  )
}
