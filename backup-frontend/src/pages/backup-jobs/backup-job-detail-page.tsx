import { useEffect, useRef, useState } from 'react'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { QueryState } from '@/components/data/query-state'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { SkippedFilesBadge } from '@/features/backups/skipped-files'
import { useAgents } from '@/features/agents/hooks'
import { AgentLogs } from '@/features/agent-logs/agent-logs'
import { archiveBackupJob, getBackupJob, getBackupJobHealth, getHealthTimeline } from '@/features/backup-jobs/api'
import { useBackupJobs, useRestorePoints, useRunBackupJob, useToggleBackupJob } from '@/features/backup-jobs/hooks'
import { ChainCard } from '@/features/backup-jobs/chain-card'
import { JobHistory } from '@/features/backup-jobs/job-history'
import { jobStatus, jobStatusLabel, jobStatusLevel } from '@/features/backup-jobs/job-status'
import { JobSections } from '@/features/backup-jobs/job-sections'
import { editSections, type EditSection } from '@/features/backup-jobs/job-wizard-model'
import { backupTypeOrder, planEntry, type BackupJob } from '@/features/backup-jobs/types'
import { useBackup, useBackups } from '@/features/backups/hooks'
import { usePlanAccess } from '@/features/subscription/plan-access'
import { PlanAccessNotice } from '@/features/subscription/plan-access-notice'
import { isActiveRun } from '@/features/backups/presentation'
import { useTenant } from '@/features/tenancy/use-tenant'
import { ApiError } from '@/lib/api/client'
import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Tabs } from '@/components/ui/tabs'
import { Card } from '@/components/ui/card'
import { SettingRow, SettingRows } from '@/components/ui/section'
import { statusLabel } from '@/lib/status'
import { oneOf, useUrlParams } from '@/features/lists/url-params'
import { formatDateTime } from '@/lib/format'
import { actionName } from '@/lib/accessible-name'

const tabs = [
  { value: 'overview', get label() { return tx('Özet') } },
  { value: 'chain', get label() { return tx('Zincir') } },
  { value: 'history', get label() { return tx('Geçmiş') } },
  { value: 'logs', get label() { return tx('Günlükler') } },
] as const

function JobDetail({ job }: { job: BackupJob }) {
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const location = useLocation()
  const listSearch = (location.state as { listSearch?: string } | null)?.listSearch ?? ''
  const requestedEdit = new URLSearchParams(location.search).get('edit')
  const initialEdit = (editSections as readonly string[]).includes(requestedEdit ?? '') ? requestedEdit as EditSection : null
  const navigate = useNavigate()
  const client = useQueryClient()
  const base = `/tenants/${tenantId}`
  const { get, update } = useUrlParams()
  const chainAvailable = job.configuration.engine === 'mssql' && !job.configuration.copyOnly
  const availableTabs = chainAvailable ? tabs : tabs.filter(item => item.value !== 'chain')
  const tab = oneOf(get('tab'), availableTabs.map(item => item.value)) ?? 'overview'
  const [confirm, setConfirm] = useState(false)
  const [settingOpen, setSettingOpen] = useState(false)
  const editing = tab === 'overview' && settingOpen
  const [startedRun, setStartedRun] = useState<string>()
  const [actionError, setActionError] = useState<unknown>(null)
  const health = useQuery({ queryKey: ['tenant', tenantId, 'backup-jobs', job.id, 'health'], queryFn: ({ signal }) => getBackupJobHealth(tenantId, job.id, signal) })
  const timeline = useQuery({ queryKey: ['tenant', tenantId, 'backup-jobs', 'health-timeline'], queryFn: ({ signal }) => getHealthTimeline(tenantId, signal) })
  const detail = useQuery({ queryKey: ['tenant', tenantId, 'backup-jobs', job.id, 'detail'], queryFn: ({ signal }) => getBackupJob(tenantId, job.id, signal) })
  const detailed = detail.data ?? job
  const restorePoints = useRestorePoints(job.id, tab === 'chain')
  const agents = useAgents(tenantId)
  const successes = useBackups({ status: 'Succeeded', jobId: job.id, page: 1, pageSize: 1 })
  const active = Boolean(job.lastRun && isActiveRun(job.lastRun.status))
  const lastRun = useBackup(active ? job.lastRun!.id : '')
  const run = useRunBackupJob()
  const access = usePlanAccess()
  const toggle = useToggleBackupJob()
  const archive = useMutation({ mutationFn: () => archiveBackupJob(tenantId, job.id), onSuccess: async () => {
    await Promise.all(['backup-jobs', 'dashboard', 'backup-runs'].map(key => client.invalidateQueries({ queryKey: ['tenant', tenantId, key], refetchType: 'none' })))
    navigate(`${base}/backup-jobs`)
  } })
  const days = timeline.data?.jobs.find(item => item.jobId === job.id)?.days ?? []
  const offline = agents.data?.find(agent => agent.agentId === job.agentId)?.connectivity === 'offline'
  const failedRecently = days.some(day => day.status === 'Failed')
  const hasSucceeded = (successes.data?.totalCount ?? 0) > 0
  const status = job.agentRevoked ? 'revoked' as const : health.data && timeline.data && successes.data && agents.data
    ? jobStatus({ job, health: health.data, failedRecently, hasSucceeded, offline, running: active }) : undefined
  const reasons = health.data ? Object.values(health.data.factors).map(factor => factor.reason) : []
  const reason = status === 'revoked' ? tx('Bu bilgisayar iptal edildi; yeni bir yedekleme işi oluşturun.')
    : status !== 'attention' ? null
    : offline ? tx('Yedekleme bilgisayarı çevrimdışı.')
    : reasons.includes('chain_broken') ? tx('Zincir koptu; yeni bir tam yedek alın.')
    : !hasSucceeded && failedRecently ? tx('İlk yedek alınamadı.')
    : reasons.includes('backup_stale') || reasons.includes('backup_missing') ? tx('Son başarılı yedek, planlanan periyodu aştı.')
    : reasons.includes('capacity_critical') ? tx('Depolama alanı doluyor')
    : reasons.includes('no_verified_replica') || reasons.includes('replicas_missing') ? tx('Kullanılabilir doğrulanmış kopya yok.')
    : reasons.includes('restore_failed') ? tx('Son izole geri yükleme testi başarısız oldu.') : null
  const wasActive = useRef(active)
  useEffect(() => {
    if (wasActive.current && !active) void Promise.all(['backup-jobs', 'backup-runs', 'dashboard'].map(key => client.invalidateQueries({ queryKey: ['tenant', tenantId, key] })))
    wasActive.current = active
  }, [active, client, tenantId])
  const next = job.enabled && !job.agentRevoked ? job.plan?.entries.filter(entry => entry.schedule.enabled && entry.schedule.nextOccurrenceAt).map(entry => Date.parse(entry.schedule.nextOccurrenceAt!)).sort((a, b) => a - b)[0] : undefined
  const lastSuccess = successes.data?.items?.[0]
  const wasSettingOpen = useRef(settingOpen)
  useEffect(() => {
    if (wasSettingOpen.current && !settingOpen && requestedEdit) update({ edit: undefined }, { replace: true, state: location.state })
    wasSettingOpen.current = settingOpen
  }, [settingOpen, requestedEdit, update, location.state])
  const badges = (status || !job.enabled) && <>
    {status && <span role="status" className="inline-flex flex-wrap items-center gap-2"><StatusBadge level={jobStatusLevel[status]}>{jobStatusLabel(status, lastRun.data?.attempts.at(-1)?.progressPercent)}</StatusBadge><SkippedFilesBadge skipped={job.lastRun?.status === 'Succeeded' ? lastSuccess?.skippedFiles : null} /></span>}
    {!job.enabled && status !== 'paused' && <StatusBadge level="neutral">{tx('Devre dışı')}</StatusBadge>}
  </>
  const subject = `${job.agentName ?? tx('Adsız bilgisayar')} · ${job.configuration.database}`
  const overlap = actionError instanceof ApiError && actionError.status === 409 && actionError.activeRunId
  return <div className="min-w-0 space-y-4">
    <PageHeader crumbs={[{ label: tx('Yedekleme işleri'), to: `${base}/backup-jobs${listSearch}` }, { label: job.name }]} title={job.name} description={editing && badges ? <>{subject} {badges}</> : subject}
      tabs={<Tabs label={tx('Yedekleme işi bölümleri')} idPrefix="job" value={tab} items={availableTabs} onChange={value => update({ tab: value === 'overview' ? undefined : value, edit: undefined, page: undefined, q: undefined, status: undefined }, { state: location.state })} />}
      meta={!editing && badges}
      actions={large && <>
        {!editing && <>
          {job.configuration.engine === 'mssql' && detailed.restorableWindow && detailed.restorableWindow.pathCount > 0 && <Link className={buttonVariants({ variant: 'outline' })} to={`${base}/backup-jobs/${job.id}/restore`}>{tx('Geri yükle')}</Link>}
          <Button disabled={run.isPending || run.blocked || !job.enabled || job.agentRevoked} onClick={event => { if (event.detail > 1) return; setActionError(null); setStartedRun(undefined); void run.run(job.id, 'Full').then(result => { if (result) setStartedRun(result.id) }).catch(setActionError) }}>{tx('Şimdi yedekle')}</Button>
          {planEntry(job, 'Full')?.schedule.enabled && <Button variant="outline" disabled={toggle.isPending || job.agentRevoked} onClick={() => { setActionError(null); toggle.mutate({ id: job.id, enabled: !job.enabled }, { onError: setActionError }) }}>{job.enabled ? tx('Zamanlamayı durdur') : tx('Zamanlamayı sürdür')}</Button>}
        </>}
        <DropdownMenu><DropdownMenuTrigger className={buttonVariants({ variant: 'outline' })}>{tx('Diğer')}</DropdownMenuTrigger><DropdownMenuContent><DropdownMenuItem onClick={() => setConfirm(true)}>{tx('Korunan veriyi kaldır…')}</DropdownMenuItem></DropdownMenuContent></DropdownMenu>
      </>} />
    <div role="tabpanel" id={`job-panel-${tab}`} aria-labelledby={`job-tab-${tab}`} className="space-y-4">
    <PlanAccessNotice access={access} />
    {detail.data?.restoreOnlyByDownload && <Notice tone="warning">{tx('Bu yedeklerin türü veya saklandığı yer doğrudan geri yüklemeye izin vermiyor; yedek dosyalarını indirebilirsiniz.')}</Notice>}
    {(detail.isError || health.isError || timeline.isError || agents.isError || successes.isError) && <ErrorNotice title={tx('Sağlık bilgisi alınamadı.')} error={detail.error ?? health.error ?? timeline.error ?? agents.error ?? successes.error} />}
    {actionError !== null && (overlap
      ? <Notice title={tx('Zaten sürüyor')} action={<Link className={linkClass} to={`${base}/backup-runs/${overlap}`}>{tx('Süren denemeyi aç')}</Link>}>{tx('Başka bir yedekleme denemesi sürdüğü için yenisi başlatılmadı.')}</Notice>
      : <ErrorNotice title={tx('İşlem tamamlanamadı')} error={actionError} />)}
    {!editing && startedRun && !(job.lastRun?.id === startedRun && !active) && <Notice tone="success" title={tx('Yedekleme denemesi başlatıldı')}><Link className={linkClass} to={`${base}/backup-runs/${startedRun}`}>{tx('Denemeyi aç')}</Link></Notice>}
    {tab === 'overview' && <JobSections job={job} initialEdit={initialEdit} onOpenChange={setSettingOpen}>
      {(reason || offline || reasons.includes('capacity_critical')) && <p className="text-sm text-muted-foreground">
        {reason}{' '}
        {offline && <Link className={linkClass} to={`${base}/agents/${job.agentId}`}>{tx('Bilgisayarı kontrol et')}</Link>}
        {!offline && reasons.includes('capacity_critical') && <Link className={linkClass} to={`${base}/storage`}>{tx('Depolamayı yönet')}</Link>}
      </p>}
      {detail.data?.olderBackupsKept && <p className="text-sm text-muted-foreground">{job.configuration.engine === 'file-system'
        ? tx('Daha yeni yedeklerde dosyalar alınamadığı için eksiksiz bir eski yedek de saklanıyor.')
        : tx('Bazı eski yedekler, daha yeni yedekleri veya saklamayı seçtiğiniz yedekleri geri yükleyebilmek için hâlâ duruyor.')}</p>}
      {(next || lastSuccess) && <p className="flex flex-wrap gap-x-4 text-sm text-muted-foreground">
        {next && <span>{tx('Sıradaki')}: {formatDateTime(new Date(next))}</span>}
        {lastSuccess && <span>{tx('Son başarılı yedek')}: <Link className={linkClass} to={`${base}/backup-runs/${lastSuccess.id}`}>{formatDateTime(lastSuccess.completedAt ?? lastSuccess.createdAt)}</Link></span>}
      </p>}
    </JobSections>}
    {tab === 'chain' && <div className="space-y-2">
      <QueryState isPending={detail.isPending || restorePoints.isPending} error={detail.error ?? restorePoints.error} onRetry={() => void Promise.all([detail.refetch(), restorePoints.refetch()])}>
        <ChainCard job={detailed} resolution={restorePoints.data} />
      <Card padding="none" className="px-6 py-3">
        <p className="mb-1 text-sm font-semibold text-foreground">{tx('Yedeklemeyi başlat')}</p>
        <SettingRows>
          {backupTypeOrder.map(type => {
            const enabled = Boolean(planEntry(job, type)?.schedule.enabled)
            const state = detailed.chain?.admissionState
            const chainReason = type !== 'Full' && state !== 'Active'
              ? state === 'Broken' ? tx('Zincir koptu; önce yeni bir tam yedek alın.')
                : state === 'Closed' ? tx('Zincir kapandı; önce yeni bir tam yedek alın.')
                : tx('Önce tam yedek alın.')
              : null
            const jobBlocked = !job.enabled || job.agentRevoked || run.blocked || run.isPending
            const canRun = type === 'Full' ? !jobBlocked : !jobBlocked && enabled && !chainReason
            const nextAt = planEntry(job, type)?.schedule.nextOccurrenceAt
            const explanation = !job.enabled ? tx('İş devre dışı; önce zamanlamayı sürdürün.')
              : !enabled ? type === 'Full' ? tx('Zamanlanmadı; elle başlatılabilir.') : tx('Bu tür zamanlanmadı; başlatmak için Zamanlama bölümünde etkinleştirin.')
              : chainReason ?? (nextAt ? tx('Sonraki: {0}', { '0': formatDateTime(nextAt) }) : '')
            return <SettingRow className="py-1.5" key={type} name={statusLabel('backupType', type)} value={explanation}
              action={<Button size="sm" variant="outline" disabled={!canRun} aria-label={actionName(tx('Yedekle'), statusLabel('backupType', type))}
                onClick={event => { if (event.detail > 1) return; setActionError(null); setStartedRun(undefined); void run.run(job.id, type).then(result => { if (result) setStartedRun(result.id) }).catch(setActionError) }}>
                {tx('Yedekle')}
              </Button>} />
          })}
        </SettingRows>
      </Card>
      </QueryState>
    </div>}
    {tab === 'history' && <JobHistory jobId={job.id} />}
    {tab === 'logs' && <AgentLogs tenantId={tenantId} jobId={job.id} />}
    </div>
    <ConfirmDialog destructive open={confirm} onClose={() => setConfirm(false)} title={tx('Korunan veriyi kaldır…')} name={job.name} pending={archive.isPending} error={archive.error} confirmLabel={tx('Korunan veriyi kaldır')} onConfirm={() => archive.mutate()} consequence={{ what: tx('Yedekleriniz silinmez; bu iş artık çalışmaz ve listede görünmez.'), who: job.name, reversible: tx('Bu işlem geri alınamaz.') }} />
  </div>
}


export function BackupJobDetailPage() {
  useLanguage()
  const { id } = useParams()
  const { tenantId } = useTenant()
  const jobs = useBackupJobs()
  const job = jobs.data?.find(item => item.id === id)
  return <QueryState isPending={jobs.isPending} error={jobs.error}>
    {job ? <JobDetail key={job.id} job={job} />
      : <EmptyState message={tx('Yedekleme işi bulunamadı.')} action={<Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-jobs`}>{tx('Yedekleme işlerine git')}</Link>} />}
  </QueryState>
}
