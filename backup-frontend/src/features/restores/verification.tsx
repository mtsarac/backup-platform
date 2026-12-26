import { tx, useLanguage } from '@/lib/i18n'
import { Select } from '@/components/ui/text-input'
import { restorePath } from '@/lib/routes'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { DataTable } from '@/components/data/data-table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { StatusBadge } from '@/components/ui/status-badge'
import { restoreIneligibility } from '@/features/artifacts/restore-eligibility'
import type { BackupArtifact } from '@/features/artifacts/types'
import { useRestores, useRestoreTargets, useStartRestoreVerification } from './hooks'
import { verificationCleanupText } from './presentation'
import { formatDateTime, formatDuration } from '@/lib/format'
import { useIdempotencyKey } from '@/lib/idempotency-key'
import { errorMessage } from '@/lib/api/failure-messages'
import { statusLabel } from '@/lib/status'

import { sortProps, useListState } from '@/features/lists/use-list-state'
import { restoreStatuses } from './presentation'
const listConfig = { search: true, pageSize: 10, filters: { status: restoreStatuses }, sort: { first: { createdAt: 'desc', status: 'asc', agentId: 'asc' }, default: { key: 'createdAt', dir: 'desc' } } } as const
export function ArtifactVerificationSection({ tenantId, artifact, readOnly = false }: { tenantId: string; artifact: BackupArtifact; readOnly?: boolean }) {
  useLanguage()
  const state = useListState(listConfig)
  const history = useRestores({ purpose: 'Verification', artifactId: artifact.id, pageSize: state.pageSize, ...(state.page > 1 && { page: state.page }), ...(state.search.trim() && { search: state.search.trim() }), ...(state.filters.status && { status: state.filters.status }), ...(!state.defaultSort && { sort: state.sort.key, dir: state.sort.dir }) })
  if (restoreIneligibility(artifact)) return null
  const rows = history.data?.items ?? []
  return <Section flush={rows.length > 0 || state.filtering} title={tx("Geri yükleme testi")} description={tx("Backup'ın gerçekten geri yüklenebildiğini geçici, izole bir Database üzerinde kanıtlayın.")}>
    <div className="space-y-4">
      {history.error ? <ErrorNotice title={tx("Restore testleri yüklenemedi")} error={history.error} scope="restore" onRetry={() => void history.refetch()} />
        : rows.length === 0 && !history.isPending && !state.filtering && <p className="text-sm text-muted-foreground">{tx("Henüz test edilmedi.")}</p>}
      {!readOnly && <RestoreTestStarter tenantId={tenantId} artifact={artifact} />}
      {(rows.length > 0 || state.filtering) && <DataTable caption={tx("Son restore testleri")} emptyMessage={tx("Henüz test edilmedi.")} rows={rows} keyExtractor={row => row.id}
        sort={sortProps(state)}
        toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx('Restore testi ara'), placeholder: tx('Agent veya durum') }, facets: [{ key: 'status', label: tx('Durum'), value: state.filters.status, options: [{ value: '', label: tx('Tüm durumlar') }, ...restoreStatuses.map(value => ({ value, label: statusLabel('general', value) }))], onChange: value => state.setFilter('status', value) }], active: state.filtering, onClear: state.clear }}
        filtering={state.filtering}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={{ page: state.page, pageSize: state.pageSize, totalCount: history.data?.totalCount ?? 0, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, label: tx('Restore testi sayfaları') }}
        columns={[
        { key: 'status', header: tx('Sonuç'), card: 'status', sortable: true, render: row => <>{row.verificationOutcome ? <StatusBadge domain="verification" status={row.verificationOutcome} /> : <StatusBadge status={row.status} />}{row.cleanup && row.cleanup.state !== 'Completed' && <p className="mt-1 text-xs text-muted-foreground">{verificationCleanupText(row.cleanup)}</p>}</> },
        { key: 'createdAt', header: tx('Başlangıç'), sortable: true, render: row => formatDateTime(row.startedAt ?? row.createdAt) },
        { key: 'duration', header: tx('Süre'), render: row => row.completedAt ? formatDuration(row.startedAt, row.completedAt) : '-' },
        { key: 'agentId', header: tx('Agent'), card: 'hidden', sortable: true, render: row => <span className="break-all font-mono text-xs">{row.agentId}</span> },
        { key: 'open', header: tx('Ayrıntı'), card: 'actions', render: row => <Link className="text-primary hover:underline" to={restorePath(tenantId, row.id)}>{tx("Aç")}</Link> },
      ]} />}
    </div>
  </Section>
}

export function RestoreTestStarter({ tenantId, artifact, label, onStarted }: { tenantId: string; artifact: BackupArtifact; label?: string; onStarted?: (restoreId: string) => void }) {
  useLanguage()
  const large = useLargeScreen()
  const navigate = useNavigate()
  const targets = useRestoreTargets(artifact.id)
  const start = useStartRestoreVerification()
  const idempotencyKey = useIdempotencyKey()
  const [agentId, setAgentId] = useState('')
  const [error, setError] = useState<unknown>(null)
  if (!large) return null
  if (targets.isPending) return <p className="text-sm text-muted-foreground">{tx("Hedefler yükleniyor…")}</p>
  if (targets.error || !targets.data) return <ErrorNotice title={tx("Hedefler yüklenemedi")} error={targets.error} scope="restore" onRetry={() => void targets.refetch()} />
  const agents = targets.data.agents.filter((agent) => agent.canVerify && agent.sourceEligible)
  const target = targets.data.targets.find((item) => item.jobId === artifact.jobId)?.target
  const selectedAgent = agents.find((agent) => agent.agentId === agentId)?.agentId ?? agents[0]?.agentId ?? ''
  async function submit() {
    if (!target || !selectedAgent || start.isPending) return
    const request = { agentId: selectedAgent, target: { ...target }, options: { verifyChecksum: true, verifyBackup: true } }
    setError(null)
    try {
      const restore = await start.mutateAsync({ artifactId: artifact.id, idempotencyKey: idempotencyKey.keyFor(request), request })
      idempotencyKey.settle()
      if (onStarted) onStarted(restore.id)
      else navigate(restorePath(tenantId, restore.id))
    } catch (caught) {
      idempotencyKey.settle(caught)
      setError(caught)
    }
  }
  if (agents.length === 0) return <Notice tone="warning">{tx("Bu yedeği test edebilecek uygun bir bilgisayar yok.")}</Notice>
  if (!target) return <Notice tone="warning">{tx("Yedeğin alındığı sunucu bulunamadığı için geri yükleme testi başlatılamıyor.")}</Notice>
  return <div className="space-y-3">
    <div className="flex flex-wrap items-end gap-3">
      {agents.length > 1 && <div><label htmlFor="verify-agent" className="block text-sm font-medium">{tx("Yedekleme bilgisayarı")}</label>
        <Select id="verify-agent" value={selectedAgent} onChange={(event) => setAgentId(event.target.value)}>{agents.map((agent) => <option key={agent.agentId} value={agent.agentId}>{agent.hostName ?? agent.agentId} ({statusLabel('agent', agent.connectivity)})</option>)}</Select></div>}
      <Button variant="outline" disabled={start.isPending} onClick={() => void submit()}>{start.isPending ? tx('Başlatılıyor…') : label ?? tx('Restore testi başlat')}</Button>
    </div>
    {error != null && <p role="alert" className="text-sm text-error">{errorMessage(error, 'restore')}</p>}
  </div>
}
