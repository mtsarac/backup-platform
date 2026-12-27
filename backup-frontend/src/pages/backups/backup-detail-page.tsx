import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel } from '@/lib/status'
import { useContext, useState, type ReactNode } from 'react'
import { ArrowLeft, History } from 'lucide-react'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { QueryState } from '@/components/data/query-state'
import { ProgressBar } from '@/components/data/progress-bar'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { StatusBadge } from '@/components/ui/status-badge'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { Card } from '@/components/ui/card'
import { Dialog, DialogBody, DialogFooter, DialogPopup } from '@/components/ui/dialog-parts'
import { EmptyState } from '@/components/ui/empty-state'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { Tabs } from '@/components/ui/tabs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { linkClass } from '@/components/ui/form-styles'
import { useClientTable } from '@/features/lists/use-client-table'
import { useBackup, useBackupActions } from '@/features/backups/hooks'
import { AgentLogs } from '@/features/agent-logs/agent-logs'
import { TrustJobCertificate } from '@/features/backups/trust-job-certificate'
import { canCancelRun, canRetryRun, isActiveRun, progressStageLabel, retryStateLabels, triggerLabel } from '@/features/backups/presentation'
import { ReplicationBadge } from '@/features/backups/replication'
import { ReplicaRepair } from '@/features/backups/replica-repair'
import { SizeAnomalyComparison } from '@/features/backups/size-anomaly'
import type { BackupAttempt, BackupRun } from '@/features/backups/types'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { AuthContext } from '@/features/auth/auth-context'
import { useTenant } from '@/features/tenancy/use-tenant'
import { describeFailure, type ErrorScope } from '@/lib/api/failure-messages'
import { SkippedFilesBadge, SkippedFilesList } from '@/features/backups/skipped-files'
import { formatBytes, formatDateTime, formatDuration, formatNumber, formatPercent, formatSeconds } from '@/lib/format'
import { ArtifactActions } from '@/features/artifacts/artifact-actions'
import { ArtifactDownload } from '@/features/artifacts/artifact-download'
import { BackupFileBrowser } from '@/features/artifacts/backup-file-browser'
import { ArtifactRetention, ArtifactSummary } from '@/features/artifacts/artifact-details'
import { ArtifactTechnical } from '@/features/artifacts/artifact-technical'
import { ArtifactVerificationSection } from '@/features/restores/verification'
import { useRestorePoints, useRestores } from '@/features/restores/hooks'
import { backupFacts } from '@/features/artifacts/backup-facts'
import { restoreIneligibility } from '@/features/artifacts/restore-eligibility'
import { artifactState, deletionInProgress, retentionFact } from '@/features/artifacts/format'
import { artifactRestoreEndAt } from '@/features/artifacts/restore-end'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Breadcrumbs } from '@/components/ui/page-header'

function StagingSpaceFailure({ attempt }: { attempt: BackupAttempt | undefined }) {
  if (attempt?.stagingNeededBytes == null || attempt.stagingAvailableBytes == null) return null
  return <Notice tone="warning">{tx("Hazırlama alanında {1} bayt boş; en az {0} bayt gerekiyor. Yedekleme başlatılmadı.", {
    '0': formatNumber(attempt.stagingNeededBytes), '1': formatNumber(attempt.stagingAvailableBytes),
  })}</Notice>
}

function FailureDetailLine({ detail }: { detail?: string | null }) {
  if (!detail) return null
  return <p className="break-words text-sm text-foreground">{tx('Okunamayan dosya veya klasör: {0}', { '0': detail })}</p>
}

type Tab = 'summary' | 'browse' | 'attempts' | 'chain' | 'replication' | 'files' | 'restoreTest' | 'technical'

function runTechnicalItems(run: BackupRun): TechnicalItem[] {
  const { retry, retention } = run
  return [
    { label: tx("Yedekleme denemesi kimliği"), value: run.id },
    { label: tx("Tetikleyici"), value: triggerLabel(run.triggerType) },
    { label: tx("Planlanan zaman"), value: formatDateTime(run.scheduledFor) },
    { label: tx("Planlama gecikmesi"), value: run.scheduleDelaySeconds == null ? '-' : formatSeconds(run.scheduleDelaySeconds) },
    { label: tx("Yedek türü"), value: statusLabel('backupType', run.backupType) },
    { label: run.configuration.engine === 'file-system' ? tx("Kaynak türü") : tx("Veritabanı motoru"), value: statusLabel('engine', run.configuration.engine) },
    { label: tx("Deneme sayısı"), value: `${run.currentAttemptNumber} / ${retry.maxAttempts}` },
    { label: tx("Oluşturulma"), value: formatDateTime(run.createdAt) },
    { label: tx("Yedekleme bilgisayarı alım son zamanı"), value: formatDateTime(run.claimDeadline) },
    { label: tx("İptal isteği"), value: formatDateTime(run.cancellationRequestedAt) },
    { label: tx("Bitiş"), value: formatDateTime(run.completedAt) },
    { label: tx("Yeniden deneme durumu"), value: retryStateLabels[retry.state] ?? retry.state },
    ...(run.chain ? [
      { label: tx("Zincir kimliği"), value: run.chain.id },
      ...run.chain.members.filter(member => member.runId === run.id && member.firstLsn != null && member.lastLsn != null)
        .map(member => ({ label: tx("{0} LSN aralığı", { '0': statusLabel('backupType', member.backupType) }), value: `${member.firstLsn} - ${member.lastLsn}` })),
      ...(run.chain.brokenReason ? [{ label: tx('Zincir kopma nedeni kodu'), value: run.chain.brokenReason }] : []),
    ] : []),
    ...(run.status !== 'RetryPending' && retry.nextAttemptAt ? [{ label: tx("Sonraki deneme"), value: formatDateTime(retry.nextAttemptAt) }] : []),
    { label: tx("Çakışma politikası"), value: retry.overlapPolicy === 'Skip' ? tx('Aktif iş varsa atla') : tx('Sıraya al') },
    { label: tx("Yeniden deneme ilk gecikmesi"), value: formatSeconds(retry.policy.initialDelaySeconds) },
    { label: tx("Yeniden deneme üst gecikmesi"), value: formatSeconds(retry.policy.maxDelaySeconds) },
    { label: tx("Geri çekilme"), value: tx("{0} · Jitter {1}", { "0": retry.policy.backoff, "1": retry.policy.jitter }) },
    { label: tx("{0} (yedekleme sırasındaki ayar)", { "0": tx("Saklama") }), value: retention?.enabled ? formatSeconds(retention.keepForSeconds) : tx('Otomatik silme kapalı') },
    { label: tx("{0} (yedekleme sırasındaki ayar)", { "0": tx("Silme bekleme süresi") }), value: retention?.enabled ? formatSeconds(retention.deleteGracePeriodSeconds) : '-' },
  ]
}

function attemptTechnicalItems(attempt: BackupAttempt): TechnicalItem[] {
  return [
    { label: tx("Tetikleyici"), value: triggerLabel(attempt.trigger) },
    { label: tx("Aşama"), value: progressStageLabel(attempt.progressStage) },
    { label: tx("Oluşturulma"), value: formatDateTime(attempt.createdAt) },
    { label: tx("Bitiş"), value: formatDateTime(attempt.completedAt) },
    { label: tx("Son ilerleme"), value: formatDateTime(attempt.progressAt) },
    ...(attempt.retryable == null ? [] : [{ label: tx("Otomatik yeniden deneme"), value: attempt.retryable ? tx('Otomatik yeniden denemeye uygun (politika sınırları içinde).') : tx('Otomatik yeniden denemeye uygun değil; elle yeniden deneme ayrı bir işlemdir.') }]),
  ]
}

function AttemptProgress({ attempt }: { attempt: BackupAttempt }) {
  useLanguage()
  const percent = attempt.progressPercent == null ? undefined : Math.min(100, Math.max(0, attempt.progressPercent))
  return <div className="space-y-2">
    <p className="text-sm text-muted-foreground">{tx("İlerleme:")}{' '}{percent == null ? tx('Yüzde bildirilmedi') : formatPercent(percent)}</p>
    <ProgressBar label={tx("{0}. deneme ilerlemesi", { "0": attempt.number })} value={percent} />
  </div>
}

type AttemptSortKey = 'number' | 'status' | 'startedAt' | 'duration' | 'progress'

function AttemptsTable({ attempts, onSummary, scope }: { attempts: readonly BackupAttempt[]; onSummary: () => void; scope?: ErrorScope }) {
  useLanguage()
  const [status, setStatus] = useState('')
  const statuses = [...new Set(attempts.map((attempt) => attempt.status))]
  const table = useClientTable<BackupAttempt, AttemptSortKey>({
    rows: attempts,
    searchText: (attempt) => [attempt.number, triggerLabel(attempt.trigger), statusLabel('general', attempt.status), progressStageLabel(attempt.progressStage)].join(' '),
    sortValue: (attempt, key) => key === 'number' ? attempt.number
        : key === 'startedAt' ? attempt.startedAt
          : key === 'duration' ? (attempt.startedAt ? (attempt.completedAt ? Date.parse(attempt.completedAt) : Date.now()) - Date.parse(attempt.startedAt) : null)
            : attempt.progressPercent,
    first: { number: 'asc', status: 'asc', startedAt: 'desc', duration: 'desc', progress: 'desc' },
    defaultSort: { key: 'number', dir: 'asc' },
    filter: status ? (attempt) => attempt.status === status : undefined,
  })
  const clear = () => {
    table.setSearch('')
    setStatus('')
  }
  const columns: Column<BackupAttempt>[] = [
    { key: 'number', header: tx('Deneme'), sortable: true, numeric: true, render: (attempt) => tx('{0}. deneme', { '0': attempt.number }) },
    { key: 'status', header: tx('Durum'), sortable: true, render: (attempt) => <div className="space-y-1"><div className="flex flex-wrap items-center gap-1"><StatusBadge status={attempt.status} className="whitespace-nowrap" /><ReplicationBadge replication={attempt.replication} /></div>{attempt.reasonCode ? <ErrorNotice failureCode={attempt.reasonCode} scope={scope}><FailureDetailLine detail={attempt.failureDetail} /></ErrorNotice> : <StagingSpaceFailure attempt={attempt} />}</div> },
    { key: 'startedAt', header: tx('Başlangıç'), sortable: true, wrap: true, render: (attempt) => formatDateTime(attempt.startedAt) },
    { key: 'duration', header: tx('Süre'), sortable: true, render: (attempt) => formatDuration(attempt.startedAt, attempt.completedAt) },
    { key: 'progress', header: tx('İlerleme'), sortable: true, numeric: true, render: (attempt) => attempt.progressPercent == null ? tx('Yüzde bildirilmedi') : formatPercent(attempt.progressPercent) },
    { key: 'artifacts', header: tx('Yedek dosyaları'), render: (attempt) => attempt.artifacts.length === 0 ? tx('Bu denemede kayıtlı yedek dosyası yok.') : attempt.artifacts.map((item) => formatBytes(item.sizeBytes)).join(', ') },
  ]
  const statusFacet: DataTableFacet = { key: 'status', label: tx('Durum'), value: status, onChange: setStatus, options: [{ value: '', label: tx('Tüm durumlar') }, ...statuses.map((value) => ({ value, label: statusLabel('general', value) }))] }
  return <DataTable
    rows={table.items}
    columns={columns}
    keyExtractor={(attempt) => attempt.id}
    caption={tx('Yedekleme denemeleri')}
    sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as AttemptSortKey, dir) }}
    toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Ara'), placeholder: tx('Deneme, durum veya aşama') }, facets: [statusFacet], active: table.filtering, onClear: clear }}
    emptyMessage={tx('Henüz deneme oluşturulmadı.')}
    emptyAction={attempts.length === 0 ? <Button variant="outline" onClick={onSummary}>{tx('Özet')}</Button> : undefined}
    onClearFilters={table.filtering ? clear : undefined}
    pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Deneme sayfaları') }}
  />
}

type ChainMember = NonNullable<BackupRun['chain']>['members'][number]
type ChainMemberSortKey = 'backupType' | 'createdAt' | 'sizeBytes'

function ChainMembersTable({ members, currentRunId, tenantId }: { members: readonly ChainMember[]; currentRunId: string; tenantId: string }) {
  useLanguage()
  const [backupType, setBackupType] = useState('')
  const types = [...new Set(members.map(member => member.backupType))]
  const table = useClientTable<ChainMember, ChainMemberSortKey>({
    rows: members,
    searchText: member => [statusLabel('backupType', member.backupType), formatDateTime(member.createdAt), formatBytes(member.sizeBytes)].join(' '),
    sortValue: (member, key) => key === 'backupType' ? statusLabel('backupType', member.backupType) : key === 'sizeBytes' ? member.sizeBytes : member.createdAt,
    first: { createdAt: 'desc', backupType: 'asc', sizeBytes: 'desc' },
    defaultSort: { key: 'createdAt', dir: 'desc' },
    filter: backupType ? member => member.backupType === backupType : undefined,
  })
  const clear = () => {
    table.setSearch('')
    setBackupType('')
  }
  const columns: Column<ChainMember>[] = [
    { key: 'backupType', header: tx('Yedek türü'), sortable: true, render: member => <span className="flex flex-wrap items-center gap-2">{statusLabel('backupType', member.backupType)}{member.runId === currentRunId && <Badge>{tx('Bu yedek')}</Badge>}</span> },
    { key: 'createdAt', header: tx('Zaman'), sortable: true, wrap: true, render: member => formatDateTime(member.createdAt) },
    { key: 'sizeBytes', header: tx('Boyut'), sortable: true, numeric: true, render: member => formatBytes(member.sizeBytes) },
    { key: 'open', header: tx('Yedekleme denemesi'), render: member => {
      const label = `${tx('Yedeği aç')} · ${statusLabel('backupType', member.backupType)} · ${formatDateTime(member.createdAt)}`
      return <Link className={linkClass} to={`/tenants/${tenantId}/backup-runs/${member.runId}`} title={label}>{tx('Yedeği aç')}</Link>
    } },
  ]
  const typeFacet: DataTableFacet = { key: 'backupType', label: tx('Yedek türü'), value: backupType, onChange: setBackupType, options: [{ value: '', label: tx('Tüm türler') }, ...types.map(value => ({ value, label: statusLabel('backupType', value) }))] }
  return <DataTable
    rows={table.items}
    columns={columns}
    keyExtractor={member => member.artifactId}
    caption={tx('Zincirdeki yedekler')}
    sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as ChainMemberSortKey, dir) }}
    toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Ara'), placeholder: tx('Yedek türü veya tarih') }, facets: [typeFacet], active: table.filtering, onClear: clear }}
    emptyMessage={tx('Bu filtrelerle yedek bulunamadı.')}
    onClearFilters={table.filtering ? clear : undefined}
    pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Zincir sayfaları') }}
  />
}

function FactCard({ label, children, text }: { label: string; children: ReactNode; text?: string | null }) {
  return <div className="min-w-0 space-y-1">
    <dt className="whitespace-nowrap text-sm text-muted-foreground">{label}</dt>
    <dd className="space-y-1 text-sm text-foreground">{children}{text && <p className="break-words text-muted-foreground">{text}</p>}</dd>
  </div>
}

export function BackupDetailPage() {
  useLanguage()
  const { id = '' } = useParams()
  const { tenantId } = useTenant()
  return <BackupDetail key={`${tenantId}:${id}`} id={id} />
}

function BackupDetail({ id }: { id: string }) {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const auth = useContext(AuthContext)
  const navigate = useNavigate()
  const { search } = useLocation()
  const query = useBackup(id)
  const actions = useBackupActions(id)
  const [notice, setNotice] = useState('')
  const [tab, setTab] = useState<Tab>('summary')
  const [confirmCancel, setConfirmCancel] = useState(false)
  const [showWholeDownload, setShowWholeDownload] = useState(false)
  const [wholeDownloadOpened, setWholeDownloadOpened] = useState(false)
  const run = query.data
  const artifact = run?.attempts.flatMap(attempt => attempt.artifacts).at(-1)
  const replication = run?.replication ?? artifact?.replication
  const restoreTests = useRestores({ purpose: 'Verification', artifactId: artifact?.id, pageSize: 10 }, Boolean(artifact?.id))
  const latestRestoreTest = restoreTests.data?.items?.[0]
  const restoreTestOutcome = restoreTests.isPending || restoreTests.error ? undefined : latestRestoreTest ? latestRestoreTest.verificationOutcome ?? latestRestoreTest.status : null
  const facts = artifact ? backupFacts(artifact, restoreTestOutcome) : undefined
  const busy = actions.retry.isPending || actions.cancel.isPending || actions.pause.isPending || actions.resume.isPending
  const chained = Boolean(run?.chain && run.configuration.engine === 'mssql')
  const pointWindow = artifact && Number.isFinite(Date.parse(artifact.createdAt)) ? { from: new Date(Date.parse(artifact.createdAt) - 30 * 86_400_000).toISOString(), to: new Date(Date.parse(artifact.createdAt) + 30 * 86_400_000).toISOString() } : null
  const points = useRestorePoints({ jobId: run?.jobId ?? '', from: pointWindow?.from ?? '', to: pointWindow?.to ?? '' }, chained && Boolean(pointWindow))
  const chainMoment = chained && artifact ? artifactRestoreEndAt(artifact, points.data) : null
  const restoreLink = run?.status === 'Succeeded' && artifact && !deletionInProgress(artifact) ? chained
    ? chainMoment && artifact.replicas.some((r) => r.verificationState === 'Verified' && r.usable) ? `/tenants/${tenantId}/backup-jobs/${run.jobId}/restore?at=${encodeURIComponent(chainMoment)}` : null
    : artifactState(artifact) !== 'DeleteFailed' && !restoreIneligibility(artifact) ? `/tenants/${tenantId}/backup-runs/${run.id}/restore` : null
    : null
  async function perform(action: 'retry' | 'cancel' | 'pause' | 'resume') {
    setNotice('')
    actions.retry.reset()
    actions.cancel.reset()
    actions.pause.reset()
    actions.resume.reset()
    try {
      const response: BackupRun = await actions[action].mutateAsync()
      setNotice(action === 'pause' ? tx('Duraklatma isteği iletildi.') : action === 'resume' ? tx('Aktarım devam etmek üzere sıraya alındı.') : action === 'retry' ? tx('Yeni deneme sıraya alındı.') : response.status === 'Cancelled' ? tx('Yedekleme denemesi iptal edildi.') : tx('İptal isteği iletildi. Yedekleme bilgisayarının işlemi durdurması bekleniyor.'))
      setConfirmCancel(false)
    } catch {
    }
  }

  const isFileBackup = run?.configuration.engine === 'file-system'
  const tabs: { value: Tab; label: string }[] = [
    { value: 'summary', label: tx('Özet') },
    ...(isFileBackup ? [{ value: 'browse' as const, label: tx('Dosyalar') }] : []),
    { value: 'attempts', label: run ? tx('Denemeler ({0})', { '0': run.attempts.length }) : tx('Denemeler') },
    ...(run?.chain ? [{ value: 'chain' as const, label: tx('Zincir') }] : []),
    { value: 'replication', label: tx('Kopyalar') },
    { value: 'files', label: tx('Dosya işlemleri') },
    { value: 'restoreTest', label: tx('Geri yükleme testi') },
    { value: 'technical', label: tx('Teknik ayrıntılar') },
  ]
  const isFileBackup = run?.configuration.engine === 'file-system'
  const failureScope: ErrorScope | undefined = isFileBackup ? 'fileBackup' : undefined
  const latest = run?.attempts.at(-1)
  const failureCode = run && (run.reasonCode ?? run.retry.lastFailureCode ?? (run.status === 'AgentLost' ? 'AgentLost' : null))
  const failureDetail = run?.failureDetail ?? latest?.failureDetail ?? null
  const shownRetention = artifact ? retentionFact(artifact) : { label: tx("Saklama"), value: '-' }
  const failure = describeFailure(failureCode, failureScope)
  const chainBroken = failureCode === 'ChainBroken'
  const broken = run?.chain?.admissionState === 'Broken' ? describeFailure(run.chain.brokenReason) : undefined
  const retryable = (run: BackupRun) => !chainBroken && canRetryRun(run.status) && run.currentAttemptNumber < run.retry.maxAttempts
  const failureNotice = (run: BackupRun) => ({
    title: tx("Yedekleme denemesi başarısız oldu"), ...failure,
    onAction: failure.actionKind && failure.actionKind !== 'retry' && (failure.actionKind !== 'backupNow' || (large && retryable(run))) ? () => {
      if (failure.actionKind === 'checkComputer') navigate(`/tenants/${tenantId}/agents/${run.agentId}`)
      else if (failure.actionKind === 'fixCredentials') navigate(`/tenants/${tenantId}/backup-jobs/${run.jobId}?edit=source`)
      else if (failure.actionKind === 'manageStorage') navigate(`/tenants/${tenantId}/storage`)
      else if (failure.actionKind === 'backupNow' && retryable(run)) void perform('retry')
    } : undefined,
  })

  return (
    <div className="space-y-6">
      <Breadcrumbs crumbs={[{ label: tx('Yedekleme denemeleri'), to: `/tenants/${tenantId}/backup-runs${search}` }, { label: run?.jobName ?? tx('Yedekleme denemesi') }]} />
      <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-3">
        <div className="min-w-0 space-y-1">
          <Link className={`inline-flex items-center gap-1 text-sm md:hidden ${linkClass}`} to={`/tenants/${tenantId}/backup-runs${search}`}><ArrowLeft aria-hidden="true" className="size-4" />{tx('Geçmişe dön')}</Link>
          <h2 className="break-words text-lg font-semibold text-foreground">{run?.jobName ?? tx('Yedekleme denemesi')}</h2>
          {run && <div className="flex flex-wrap items-center gap-2"><StatusBadge status={run.status} /><SkippedFilesBadge skipped={run.skippedFiles} />{tab !== 'replication' && <ReplicationBadge replication={run.replication} />}</div>}
        </div>
        {run && large && <div className="flex flex-wrap items-center gap-2">
          {restoreLink && <Link className={buttonVariants()} to={restoreLink}>{tx('Geri yükle')}</Link>}
          {retryable(run) && <Button disabled={busy} onClick={() => void perform('retry')}>{actions.retry.isPending ? tx('Sıraya alınıyor…') : tx('Yeniden dene')}</Button>}
          {(run.status === 'Running' || run.status === 'Leased') && <Button disabled={busy || run.pauseRequested} onClick={() => void perform('pause')}>{actions.pause.isPending || run.pauseRequested ? tx('İletiliyor…') : tx('Duraklat')}</Button>}
          {run.status === 'Paused' && <Button disabled={busy} onClick={() => void perform('resume')}>{actions.resume.isPending ? tx('Sıraya alınıyor…') : tx('Devam et')}</Button>}
          {canCancelRun(run.status) && <Button variant="destructive" disabled={busy} onClick={() => { actions.cancel.reset(); setConfirmCancel(true) }}>{actions.cancel.isPending ? tx('İletiliyor…') : tx('İptal et')}</Button>}
        </div>}
      </div>
      <QueryState isPending={query.isPending} error={query.error} empty={!query.isPending && !run} emptyState={<EmptyState icon={History} message={tx("Bu yedekleme denemesi bulunamadı. Yedekleme denemeleri listesinden yeniden seçin.")} action={<Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-runs`}>{tx("Yedekleme denemeleri")}</Link>} />}>
        {run && <>
          {tab === 'summary' && <Card as="dl" padding="lg" className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            <FactCard label={tx('Yedek sonucu')}><StatusBadge status={run.status} className="whitespace-nowrap" /></FactCard>
            <FactCard label={tx('Bütünlük')}>{facts ? <StatusBadge level={facts.integrity.level} className="whitespace-nowrap">{facts.integrity.label}</StatusBadge> : <span className="whitespace-nowrap">{tx('Ölçülmedi')}</span>}{facts?.integrity.text && <p className="break-words text-muted-foreground">{facts.integrity.text}</p>}</FactCard>
            <FactCard label={tx('Doğrulanmış kopyalar')}>{facts ? <StatusBadge level={facts.verifiedCopies.level} className="whitespace-nowrap">{facts.verifiedCopies.label}</StatusBadge> : <span className="whitespace-nowrap">{tx('Bilinmiyor')}</span>}{facts?.verifiedCopies.text && <p className="break-words text-muted-foreground">{facts.verifiedCopies.text}</p>}</FactCard>
            <FactCard label={tx('Geri yükleme testi')}>{facts ? <StatusBadge level={facts.restoreTest.level} className="whitespace-nowrap">{facts.restoreTest.label}</StatusBadge> : <span className="whitespace-nowrap">{tx('Bilinmiyor')}</span>}{facts?.restoreTest.text && <p className="break-words text-muted-foreground">{facts.restoreTest.text}</p>}</FactCard>
          </Card>}
          <ConfirmDialog destructive open={confirmCancel && canCancelRun(run.status)} onClose={() => setConfirmCancel(false)} title={tx("Bu yedekleme denemesi iptal edilsin mi?")} confirmLabel={tx("İptali onayla")}
            consequence={{
              what: tx("Yedekleme bilgisayarına iptal isteği iletilir. İşlem durana kadar deneme iptal edilmiş sayılmaz; yarım kalan yedek kullanılamaz."),
              who: tx("Yalnızca bu yedekleme denemesi etkilenir; önceki yedekleriniz korunur."),
              reversible: tx("Hayır. İptal edilen denemeyi sürdüremezsiniz; yeni bir deneme başlatmanız gerekir."),
            }}
            pending={actions.cancel.isPending} error={actions.cancel.error} onConfirm={() => void perform('cancel')} />
          {notice && run.status !== 'Succeeded' && !(run.status === 'Cancelled' && notice.startsWith(tx('İptal isteği'))) && <Notice tone="success">{notice}</Notice>}
          {actions.retry.error && <ErrorNotice error={actions.retry.error} />}
          {actions.cancel.error && !confirmCancel && <ErrorNotice error={actions.cancel.error} />}
          {actions.pause.error && <ErrorNotice error={actions.pause.error} />}
          {actions.resume.error && <ErrorNotice error={actions.resume.error} />}
          <Tabs label={tx("Yedekleme denemesi bölümleri")} idPrefix="run" value={tab} onChange={setTab} items={tabs} />
          <div role="tabpanel" id={`run-panel-${tab}`} aria-labelledby={`run-tab-${tab}`} className="space-y-6">
            {tab === 'summary' && <>
              {isFeatureEnabled('sizeAnomaly') && run.sizeAnomalyStatus === 'SizeAnomalyWarning' && <Notice tone="warning">{tx("Yedek başarıyla tamamlandı. Boyut uyarısı yedeği geçersiz kılmaz; beklenmeyen veri değişikliklerini inceleyin.")}</Notice>}
              {isFeatureEnabled('sizeAnomaly') && run.sizeAnomalyStatus === 'BaselinePending' && <p className="text-sm text-muted-foreground">{tx("Karşılaştırma için en az 3 önceki başarılı yedek gerekir.")}</p>}
              <SizeAnomalyComparison run={run} />
              {(run.status === 'Failed' || run.status === 'AgentLost') && (failure.certificateUntrusted && large
                ? <TrustJobCertificate jobId={run.jobId}>{trust => <ErrorNotice {...failureNotice(run)} trust={trust}><FailureDetailLine detail={failureDetail} /></ErrorNotice>}</TrustJobCertificate>
                : <ErrorNotice {...failureNotice(run)}><FailureDetailLine detail={failureDetail} /></ErrorNotice>)}
              <StagingSpaceFailure attempt={latest} />
              {run.status === 'RetryPending' && <Notice tone="warning">{tx("Otomatik yeniden deneme bekleniyor. Sonraki deneme:")}{' '}{formatDateTime(run.retry.nextAttemptAt)}. {describeFailure(run.retry.lastFailureCode, failureScope).what}</Notice>}
              {run.status === 'CancellationRequested' && <Notice tone="warning">{tx("İptal istendi; yedekleme denemesi henüz iptal edilmiş değildir. Yedekleme bilgisayarı sonucu bildirdiğinde durum güncellenir.")}</Notice>}
              {run.status === 'Paused' && <Notice tone="warning">{run.pauseReason === 'PausedByNetworkError' ? tx('Ağ kesintisi nedeniyle aktarım duraklatıldı. Bağlantıyı kontrol edip Devam Et ile sürdürün.') : tx('Aktarım duraklatıldı. Hazırlanmış yedek korunur; Devam Et ile aynı baytlardan sürdürülür.')}</Notice>}
              {run.skippedFiles && run.skippedFiles.count > 0 && <Notice tone="warning"><SkippedFilesList skipped={run.skippedFiles} /></Notice>}
              {isActiveRun(run.status) && latest && <Section title={tx("Güncel deneme")} description={tx("{0}. deneme · {1}", { "0": latest.number, "1": progressStageLabel(latest.progressStage) })}><AttemptProgress attempt={latest} /></Section>}
              <Section title={tx("Yedekleme denemesi özeti")}>
                <Facts columns={2}>
                  <Fact label={isFileBackup ? tx("Kaynak") : tx("Veritabanı")}>{run.configuration.database}</Fact>
                  <Fact label={tx("Yedekleme bilgisayarı")}>{run.agentName ?? '-'}</Fact>
                  <Fact label={tx("Başlangıç")}>{formatDateTime(run.startedAt)}</Fact>
                  <Fact label={tx("Bitiş")}>{formatDateTime(run.completedAt)}</Fact>
                  <Fact label={tx("Süre")}>{formatDuration(run.startedAt, run.completedAt)}</Fact>
                  <Fact label={tx("Boyut")}>{artifact ? formatBytes(artifact.sizeBytes) : '-'}</Fact>
                  <Fact label={tx("Yedek türü")}>{statusLabel('backupType', run.backupType)}</Fact>
                  <Fact label={tx("Zincir")}>{run.chain ? <span className="flex flex-wrap items-center gap-2"><StatusBadge status={run.chain.admissionState} domain="chainState" /><Button variant="ghost" size="sm" onClick={() => setTab('chain')}>{tx("Zinciri göster")}</Button></span> : tx("Zincire ait değil")}</Fact>
                  <Fact label={shownRetention.label}>{shownRetention.value}</Fact>
                </Facts>
              </Section>
            </>}
            {tab === 'browse' && isFileBackup && (auth?.user?.role === 'PlatformAdmin'
              ? <Notice tone="info">{tx('Platform yöneticileri yedek içeriğini görüntüleyemez veya indiremez.')}</Notice>
              : artifact
                ? <>
                  <BackupFileBrowser
                    tenantId={tenantId}
                    artifact={artifact}
                    mode="download"
                    onDownloadWholeBackup={artifact.state === 'Available' ? () => { setWholeDownloadOpened(true); setShowWholeDownload(true) } : undefined}
                  />
                  {wholeDownloadOpened && artifact.state === 'Available' && (
                    <Dialog.Root open={showWholeDownload} onOpenChange={next => { if (!next) setShowWholeDownload(false) }} disablePointerDismissal>
                      <Dialog.Portal keepMounted>
                        <Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
                        <DialogPopup aria-label={tx('Tüm yedeği indir')} className="max-w-5xl">
                          <DialogBody className="py-6 **:data-[slot=card]:max-w-none **:data-[slot=card]:border-0 **:data-[slot=card]:bg-transparent **:data-[slot=card]:p-0">
                            <ArtifactDownload tenantId={tenantId} artifactId={artifact.id} eligible={artifact.state === 'Available'} hidden={!showWholeDownload} defaultDecrypt />
                          </DialogBody>
                          <DialogFooter><Dialog.Close render={<Button type="button" variant="outline" />}>{tx('Kapat')}</Dialog.Close></DialogFooter>
                        </DialogPopup>
                      </Dialog.Portal>
                    </Dialog.Root>
                  )}
                </>
                : <Card padding="none"><EmptyState icon={History} message={tx("Bu denemede kayıtlı yedek dosyası yok.")} /></Card>)}
            {tab === 'attempts' && <AttemptsTable attempts={run.attempts} onSummary={() => setTab('summary')} scope={failureScope} />}
            {tab === 'chain' && run.chain && <>
              <p className="text-sm text-muted-foreground">{tx("Zincir, tam, fark ve işlem günlüğü yedeklerinin birlikte geri yüklendiği dizidir.")}{run.chain.admissionState === 'Closed' && <> {tx("Yeni bir tam yedek sonraki zinciri başlattı; bu zincir kapandı.")}</>}</p>
              {broken && <Notice tone="warning" role="alert">{[broken.what, broken.action].filter(Boolean).join(' ')}</Notice>}
              <ChainMembersTable members={run.chain.members} currentRunId={run.id} tenantId={tenantId} />
            </>}
            {tab === 'replication' && <>
              {replication && <ReplicaRepair artifact={artifact} replication={replication} />}
              {!replication && <Card padding="none"><EmptyState message={tx("Kopya bilgisi yok.")} /></Card>}
            </>}
            {tab === 'files' && (artifact ? <div className="grid items-start gap-6 lg:grid-cols-2">
              {run.skippedFiles && run.skippedFiles.count > 0 && <Notice tone="warning" className="lg:col-span-2">{tx('Bu yedekte {0} dosya alınamadı.', { '0': formatNumber(run.skippedFiles.count) })}</Notice>}
              <ArtifactSummary artifact={artifact} />
              {!deletionInProgress(artifact) && <ArtifactRetention artifact={artifact} />}
              <div className={deletionInProgress(artifact) ? 'min-w-0' : 'min-w-0 lg:col-span-2'}><ArtifactActions id={artifact.id} /></div>
            </div> : <Card padding="none"><EmptyState icon={History} message={tx("Bu denemede kayıtlı yedek dosyası yok.")} /></Card>)}
            {tab === 'restoreTest' && (artifact
              ? <ArtifactVerificationSection tenantId={tenantId} artifact={artifact} />
              : <Card padding="none"><EmptyState icon={History} message={tx("Geri yükleme testi için yedek dosyası yok.")} /></Card>)}
            {tab === 'technical' && <div role="region" aria-label={tx("Yedekleme denemesi ayrıntıları")} className="space-y-4">
              {artifact
                ? <ArtifactTechnical artifact={artifact} extraItems={[...runTechnicalItems(run), ...run.attempts.flatMap(attemptTechnicalItems)]} />
                : <TechnicalDetails items={[...runTechnicalItems(run), ...run.attempts.flatMap(attemptTechnicalItems)]} />}
              <AgentLogs tenantId={tenantId} runId={run.id} />
            </div>}
          </div>
        </>}
      </QueryState>
    </div>
  )
}
