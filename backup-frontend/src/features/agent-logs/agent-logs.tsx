import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useClientTable } from '@/features/lists/use-client-table'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Section } from '@/components/ui/section'
import { DateRangeFilter } from '@/features/lists/date-range-filter'
import { dayEndInstant, dayStartInstant } from '@/features/lists/day-range'
import { useListState } from '@/features/lists/use-list-state'
import { apiRequest, tenantPath } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'

type LogEntry = { id: string; timestamp: string; code: string; message: string; level: string; agentId: string; jobId: string | null; runId: string | null }
type Scope = { tenantId: string; agentId?: string; jobId?: string; runId?: string }
const listConfig = { filters: { from: 'date', to: 'date' }, sort: { first: { timestamp: 'desc' }, default: { key: 'timestamp', dir: 'desc' } } } as const

export function AgentLogs({ tenantId, agentId, jobId, runId }: Scope) {
  useLanguage()
  const columns: Column<LogEntry>[] = [
    { key: 'timestamp', header: tx('Zaman'), sortable: true, render: entry => formatDateTime(entry.timestamp) },
    { key: 'level', header: tx('Seviye'), sortable: true, render: entry => entry.level === 'Warning' ? tx('Uyarı') : tx('Bilgi') },
    { key: 'code', header: tx('Bileşen'), sortable: true, render: entry => entry.code.split('.')[0] },
    { key: 'message', header: tx('Mesaj'), wrap: true, sortable: true, render: entry => entry.message },
  ]
  const state = useListState(listConfig)
  const from = state.filters.from
  const to = state.filters.to
  const [level, setLevel] = useState('')
  const [text, setText] = useState('')
  const [tail, setTail] = useState(false)
  const parameters = new URLSearchParams()
  if (agentId) parameters.set('agentId', agentId)
  if (jobId) parameters.set('jobId', jobId)
  if (runId) parameters.set('runId', runId)
  if (level) parameters.set('level', level)
  if (text) parameters.set('text', text)
  const fromInstant = from ? dayStartInstant(from) : undefined
  if (fromInstant) parameters.set('from', fromInstant)
  const toInstant = to ? dayEndInstant(to) : undefined
  if (toInstant) parameters.set('to', toInstant)
  const queryString = parameters.toString()
  const query = useQuery({
    queryKey: ['tenant', tenantId, 'agent-logs', queryString],
    queryFn: ({ signal }) => apiRequest<LogEntry[]>(tenantPath(tenantId, `agent-logs?${queryString}`), { signal }),
    refetchInterval: tail ? 10_000 : false,
  })
  const table = useClientTable<LogEntry, 'timestamp' | 'level' | 'code' | 'message'>({
    rows: query.data ?? [],
    searchText: () => '',
    sortValue: (entry, key) => key === 'timestamp' ? entry.timestamp : key === 'level' ? entry.level : key === 'code' ? entry.code.split('.')[0] ?? '' : entry.message,
    first: { timestamp: 'desc', level: 'asc', code: 'asc', message: 'asc' },
    defaultSort: { key: 'timestamp', dir: 'desc' },
  })
  function download() {
    const url = URL.createObjectURL(new Blob([JSON.stringify(query.data, null, 2)], { type: 'application/json' }))
    const link = document.createElement('a')
    link.href = url
    link.download = 'agent-logs.json'
    link.click()
    URL.revokeObjectURL(url)
  }
  return <Section card flush title={tx('Bilgisayar günlükleri')} description={tx('En fazla son 1000 kayıt gösterilir.')} actions={<>
    <CheckField label={tx('Canlı takip')} checked={tail} onChange={event => setTail(event.target.checked)} />
    <Button variant="outline" onClick={() => void query.refetch()}>{tx('Yenile')}</Button>
    <Button variant="outline" disabled={!query.data?.length} onClick={download}>{tx('İndir')}</Button>
  </>}>
    <div className="mb-3"><DateRangeFilter from={from} to={to} fromLabel={tx('Başlangıç')} toLabel={tx('Bitiş')} onChange={changes => state.setFilters(changes)} /></div>
    <div className="mt-4"><DataTable rows={table.items} columns={columns} keyExtractor={entry => entry.id} caption={tx('Bilgisayar günlükleri')} isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'timestamp' | 'level' | 'code' | 'message', dir) }}
      toolbar={{ search: { value: text, onChange: setText, label: tx('Günlükte ara'), placeholder: tx('Mesaj veya bileşen') }, facets: [{ key: 'level', label: tx('Seviye'), value: level, options: [{ value: '', label: tx('Tümü') }, { value: 'Information', label: tx('Bilgi') }, { value: 'Warning', label: tx('Uyarı') }], onChange: setLevel }], active: Boolean(level || text || from || to), onClear: () => { setLevel(''); setText(''); state.clear() } }}
      filtering={Boolean(level || text || from || to)}
      onClearFilters={level || text || from || to ? () => { setLevel(''); setText(''); state.clear() } : undefined}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
      emptyMessage={tx('Bu filtrelerle günlük kaydı bulunamadı.')} /></div>
  </Section>
}
