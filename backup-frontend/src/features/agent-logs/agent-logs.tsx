import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { DataList, type Column } from '@/components/data/data-list'
import { StatusPill } from '@/components/data/status-pill'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { TextInput } from '@/components/ui/text-input'
import { CheckField } from '@/components/ui/check-field'
import { controlClass } from '@/components/ui/form-styles'
import { Section } from '@/components/ui/section'
import { apiRequest, tenantPath } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'

type LogEntry = { id: string; timestamp: string; code: string; message: string; level: string; agentId: string; jobId: string | null; runId: string | null }
type Scope = { tenantId: string; agentId?: string; jobId?: string; runId?: string }

export function AgentLogs({ tenantId, agentId, jobId, runId }: Scope) {
  useLanguage()
  const [level, setLevel] = useState('')
  const [text, setText] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [tail, setTail] = useState(false)
  const parameters = new URLSearchParams()
  if (agentId) parameters.set('agentId', agentId)
  if (jobId) parameters.set('jobId', jobId)
  if (runId) parameters.set('runId', runId)
  if (level) parameters.set('level', level)
  if (text) parameters.set('text', text)
  if (from) parameters.set('from', new Date(from).toISOString())
  if (to) parameters.set('to', new Date(to).toISOString())
  const queryString = parameters.toString()
  const query = useQuery({
    queryKey: ['tenant', tenantId, 'agent-logs', queryString],
    queryFn: ({ signal }) => apiRequest<LogEntry[]>(tenantPath(tenantId, `agent-logs?${queryString}`), { signal }),
    refetchInterval: tail ? 10_000 : false,
  })
  function download() {
    const url = URL.createObjectURL(new Blob([JSON.stringify(query.data, null, 2)], { type: 'application/json' }))
    const link = document.createElement('a')
    link.href = url
    link.download = 'agent-logs.json'
    link.click()
    URL.revokeObjectURL(url)
  }
  return <Section title={tx('Bilgisayar günlükleri')} description={tx('En fazla son 1000 kayıt gösterilir.')} actions={<>
    <CheckField label={tx('Canlı takip')} checked={tail} onChange={event => setTail(event.target.checked)} />
    <Button variant="outline" onClick={() => void query.refetch()}>{tx('Yenile')}</Button>
    <Button variant="outline" disabled={!query.data?.length} onClick={download}>{tx('İndir')}</Button>
  </>}>
    <div className="flex flex-wrap gap-3">
      <label>{tx('Seviye')}<select className={controlClass} value={level} onChange={event => setLevel(event.target.value)}><option value="">{tx('Tümü')}</option><option value="Information">{tx('Bilgi')}</option><option value="Warning">{tx('Uyarı')}</option></select></label>
      <label>{tx('Başlangıç')}<input className={controlClass} type="datetime-local" value={from} onChange={event => setFrom(event.target.value)} /></label>
      <label>{tx('Bitiş')}<input className={controlClass} type="datetime-local" value={to} onChange={event => setTo(event.target.value)} /></label>
      <Field label={tx('Metin')}>{control => <TextInput {...control} value={text} maxLength={200} onChange={event => setText(event.target.value)} />}</Field>
    </div>
    <div className="mt-4"><QueryState isPending={query.isPending} error={query.error}>
      <DataList rows={query.data ?? []} columns={[
        { key: 'timestamp', header: tx('Zaman'), render: entry => formatDateTime(entry.timestamp) },
        { key: 'level', header: tx('Seviye'), card: 'status', render: entry => <StatusPill level={entry.level === 'Warning' ? 'attention' : 'info'}>{entry.level === 'Warning' ? tx('Uyarı') : tx('Bilgi')}</StatusPill> },
        { key: 'code', header: tx('Bileşen'), render: entry => entry.code.split('.')[0] },
        { key: 'message', header: tx('Mesaj'), card: 'title', wrap: true, render: entry => entry.message },
      ] satisfies Column<LogEntry>[]} keyExtractor={entry => entry.id} caption={tx('Bilgisayar günlükleri')} emptyMessage={tx('Bu filtrelerle günlük kaydı bulunamadı.')} />
    </QueryState></div>
  </Section>
}
