import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { BackupDetailPage } from '@/pages/backups/backup-detail-page'
import { HistoryDetailSheet } from '@/pages/backups/history-detail-sheet'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { RelativeTime } from '@/components/data/relative-time'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { StatusBadge } from '@/components/ui/status-badge'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice } from '@/components/ui/notice'
import { useAgents } from '@/features/agents/hooks'
import { useBackupJobs } from '@/features/backup-jobs/hooks'
import { useBackups } from '@/features/backups/hooks'
import { groupHistoryByDay, sortHistoryEntries, toHistoryEntries, type HistoryEntry } from '@/features/backups/history'
import { dateFilterInstant, runStatuses } from '@/features/backups/presentation'
import { SizeAnomalyBadge, SizeAnomalyComparison } from '@/features/backups/size-anomaly'
import { useRestores } from '@/features/restores/hooks'
import { DateRangeFilter } from '@/features/lists/date-range-filter'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { isInvertedRange } from '@/features/lists/url-params'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { formatBytes, formatDay, formatDuration } from '@/lib/format'
import { restoreStatuses } from '@/features/restores/presentation'
import { statusLabel } from '@/lib/status'

const listConfig = {
  search: true,
  filters: { status: runStatuses, kind: ['backup', 'restore'] as const, jobId: 'text', agentId: 'text', from: 'date', to: 'date' },
  sort: { first: { createdAt: 'desc', startedAt: 'desc', status: 'asc', jobName: 'asc', size: 'asc', duration: 'asc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

export function BackupsPage() {
  useLanguage()
  const { tenantId } = useTenant()
  const state = useListState(listConfig)
  const { id } = useParams()
  const [selected, setSelected] = useState<HistoryEntry | null>(null)
  const { from: fromDay, to: toDay, status, kind, jobId, agentId } = state.filters
  const fromInstant = dateFilterInstant(fromDay)
  const toInstant = dateFilterInstant(toDay, true)
  const invalidDateRange = isInvertedRange(fromDay, toDay)
  const { kind: _kindFilter, ...serverQuery } = toServerQuery(state)
  const filters = { ...serverQuery, from: fromInstant, to: toInstant }
  const backups = useBackups(filters, { enabled: !invalidDateRange })
  const restoreStatus = status && (restoreStatuses as readonly string[]).includes(status) ? status : undefined
  const restores = useRestores({ page: state.page, pageSize: state.pageSize, status: restoreStatus, agentId: agentId || undefined, search: state.search.trim() || undefined, sort: 'createdAt', dir: 'desc', purpose: 'All' })
  const jobs = useBackupJobs({ includeArchived: true })
  const agents = useAgents(tenantId, true)
  const filtering = state.filtering
  const jobName = (jobIdValue: string) => jobs.data?.find((job) => job.id === jobIdValue)?.name
  const computerName = (agentIdValue: string) => agents.data?.find((agent) => agent.agentId === agentIdValue)?.hostName ?? undefined
  let entries = sortHistoryEntries(toHistoryEntries(backups.data?.items ?? [], restores.data?.items ?? [], computerName, jobName), state.sort.key, state.sort.dir)
  if (kind) entries = entries.filter((entry) => entry.kind === kind)
  if (jobId) entries = entries.filter((entry) => entry.kind === 'backup')
  if (status && !restoreStatus) entries = entries.filter((entry) => entry.kind === 'backup')
  if (fromInstant) entries = entries.filter((entry) => entry.kind === 'backup' || entry.at >= fromInstant)
  if (toInstant) entries = entries.filter((entry) => entry.kind === 'backup' || entry.at <= toInstant)
  const runsTotal = backups.data?.totalCount ?? 0
  const restoresTotal = (kind === 'restore' || (!kind && !jobId)) && (!status || restoreStatus) ? restores.data?.totalCount ?? 0 : 0
  const totalCount = kind === 'backup' || jobId ? runsTotal : kind === 'restore' ? restoresTotal : runsTotal + restoresTotal
  const listError = backups.error ?? restores.error
  const listPending = backups.isPending || restores.isPending
  const columns: Column<HistoryEntry>[] = [
    { key: 'createdAt', sortable: true, header: tx('Saat'), wrap: true, render: (entry) => <RelativeTime value={entry.at} /> },
    { key: 'jobName', sortable: true, card: 'title', header: tx('Başlık'), wrap: true, render: (entry) => <Button type="button" variant="link" size="sm" className="h-auto justify-start whitespace-normal text-left" aria-current={entry.kind === 'backup' && entry.id === id ? 'page' : undefined} onClick={() => setSelected(entry)}>{entry.title}</Button> },
    { key: 'computer', header: tx('Bilgisayar'), wrap: true, render: (entry) => entry.computer },
    { key: 'kind', header: tx('Tür'), render: (entry) => <Badge>{entry.kind === 'backup' ? tx('Yedekleme') : tx('Geri yükleme')}</Badge> },
    { key: 'status', sortable: true, card: 'status', header: tx('Durum'), render: (entry) => <div className="flex flex-col items-start gap-1"><StatusBadge status={entry.status} />{entry.kind === 'backup' && entry.run && <><SizeAnomalyBadge run={entry.run} /><SizeAnomalyComparison run={entry.run} /></>}</div> },
    { key: 'size', sortable: true, numeric: true, header: tx('Boyut'), render: (entry) => entry.sizeBytes === null ? '-' : formatBytes(entry.sizeBytes) },
    { key: 'duration', sortable: true, numeric: true, header: tx('Süre'), render: (entry) => formatDuration(entry.startedAt, entry.completedAt) },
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
  const kindFacet: DataTableFacet = { key: 'kind', label: tx('Tür'), value: kind, onChange: value => state.setFilter('kind', value), options: [{ value: '', label: tx('Tüm türler') }, { value: 'backup', label: tx('Yedekleme') }, { value: 'restore', label: tx('Geri yükleme') }] }
  const jobFacet: DataTableFacet = { key: 'jobId', label: tx('İş'), value: jobId, onChange: value => state.setFilter('jobId', value), options: [{ value: '', label: tx('Tüm işler') }, ...(jobs.data ?? []).map(job => ({ value: job.id, label: jobLabel(job.id) }))] }
  const agentFacet: DataTableFacet = { key: 'agentId', label: tx('Yedekleme bilgisayarı'), value: agentId, onChange: value => state.setFilter('agentId', value), options: [{ value: '', label: tx('Tüm yedekleme bilgisayarları') }, ...(agents.data ?? []).map(agent => ({ value: agent.agentId, label: agentLabel(agent.agentId) }))] }
  const dateRange = <DateRangeFilter from={fromDay} to={toDay} fromLabel={tx("Oluşturulma başlangıcı")} toLabel={tx("Oluşturulma sonu")} onChange={(which, value) => state.setFilter(which, value)} />
  const toolbar = { search: { value: state.search, onChange: state.setSearch, label: tx('Ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }, facets: [statusFacet, kindFacet, jobFacet, agentFacet], extra: dateRange, active: filtering, onClear: state.clear }
  const pagination = { page: state.page, pageSize: state.pageSize, totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: backups.isFetching || restores.isFetching, label: tx("Yedekleme sayfaları") }
  const emptyMessage = totalCount ? pastLastPageMessage() : filtering ? tx("Bu filtrelere uygun yedekleme denemesi bulunamadı.") : tx("Henüz yedekleme denemesi yok. Bir yedekleme işi çalıştığında burada görünür.")
  const retry = () => { void backups.refetch(); void restores.refetch() }
  const groups = groupHistoryByDay(entries)
  const grouped = !id && !listPending && !listError && entries.length > 0

  return (
    <div className="space-y-6">
      <div className={id ? 'grid gap-4 md:grid-cols-[minmax(0,1fr)_minmax(0,2fr)]' : undefined}>
      <div className={`min-w-0 space-y-6 ${id ? 'hidden md:block' : ''}`}>
      {filterError && <ErrorNotice title={tx("Filtre seçenekleri yüklenemedi")} error={filterError} />}
      {invalidDateRange && <div className="flex flex-wrap gap-2">{dateRange}</div>}
      {!invalidDateRange && <>
        {grouped ? groups.map((group, index) => {
          const dayLabel = formatDay(group.dayKey ? `${group.dayKey}T12:00:00` : null)
          return <section key={index} aria-label={dayLabel} className="space-y-3">
            <h2 className="text-lg font-semibold text-foreground">{dayLabel}</h2>
            <DataTable rows={group.entries} columns={columns} sort={sortProps(state)} toolbar={index === 0 ? toolbar : undefined} columnVisibility={index === 0} keyExtractor={(entry) => entry.key} caption={`${tx('Yedeklemeler')} · ${dayLabel}`} emptyMessage={emptyMessage} pagination={index === groups.length - 1 ? pagination : undefined} />
          </section>
        }) : <section key={0} aria-label={tx('Yedeklemeler')} className="space-y-3"><h2 className="sr-only">{tx('Yedeklemeler')}</h2><DataTable rows={entries} columns={id ? columns.filter((column) => column.key === 'jobName' || column.key === 'status') : columns} sort={sortProps(state)} toolbar={toolbar} keyExtractor={(entry) => entry.key} caption={tx('Yedeklemeler')} isPending={listPending} error={listError} onRetry={retry} emptyMessage={emptyMessage} emptyAction={!filtering ? <Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-jobs`}>{tx("Yedekleme işlerine git")}</Link> : undefined} onClearFilters={filtering && totalCount === 0 ? state.clear : undefined} pagination={pagination} /></section>}
      </>}
      </div>
      {id && <section aria-label={tx('Yedekleme denemesi')} className="min-w-0"><BackupDetailPage /></section>}
      </div>
      <HistoryDetailSheet entry={selected} onClose={() => setSelected(null)} />
    </div>
  )
}
