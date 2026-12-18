import { useState } from 'react'
import { Link } from 'react-router-dom'
import { AlertTriangle, Check, Circle, Clock, Plus, ShieldCheck } from 'lucide-react'
import { DataTable } from '@/components/data/data-table'
import { KpiCard } from '@/components/data/kpi-card'
import type { Column } from '@/components/data/data-list'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { QueryState } from '@/components/data/query-state'
import { RelativeTime } from '@/components/data/relative-time'
import { ProgressBar } from '@/components/data/progress-bar'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { StatusBadge, type StatusBadgeVariant } from '@/components/ui/status-badge'
import { buttonVariants } from '@/components/ui/button-variants'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { useRunBackupJob } from '@/features/backup-jobs/hooks'
import { jobStatusLabel, jobStatusLevel } from '@/features/backup-jobs/job-status'
import { type Badge, type Band, countRows, formatDay, headerBadge, lastSucceededDay, pickBand, type ProtectionRow } from '@/features/dashboard/protection'
import type { BackupRun } from '@/features/backups/types'
import { useTenant } from '@/features/tenancy/use-tenant'
import { usePlanAccess } from '@/features/subscription/plan-access'
import { PlanAccessNotice } from '@/features/subscription/plan-access-notice'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import type { StatusLevel } from '@/lib/status'
import { ProtectionStrip } from './protection-strip'
import { useProtection } from './use-protection'
import { actionName } from '@/lib/accessible-name'

type Protection = ReturnType<typeof useProtection>

const mutating = 'max-lg:hidden'
const variantOf: Record<StatusLevel, StatusBadgeVariant> = { safe: 'success', attention: 'warning', urgent: 'error', running: 'running', pending: 'pending', info: 'neutral', neutral: 'neutral' }

const badgeView: Record<Badge, () => { level: 'urgent' | 'neutral' | 'safe'; text: string }> = {
  attention: () => ({ level: 'urgent', text: tx('Dikkat gerekiyor') }),
  none: () => ({ level: 'neutral', text: tx('Henüz yedekleme yok') }),
  first: () => ({ level: 'neutral', text: tx('İlk yedek bekleniyor') }),
  current: () => ({ level: 'safe', text: tx('Hepsi güncel') }),
}

function runNote(run: BackupRun): string {
  if (run.reasonCode) return failureMessage(run.reasonCode)
  if (run.status === 'RetryPending') return tx('Yeniden deneme bekleniyor.')
  if (run.status === 'CancellationRequested') return tx('Yedekleme bilgisayarı iptali henüz tamamlamadı.')
  return '-'
}

function AttentionBand({ band, base }: { band: Band; base: string }) {
  const run = useRunBackupJob()
  const [started, setStarted] = useState<string>()
  const [error, setError] = useState<unknown>(null)
  const { row } = band
  const action = band.kind === 'attention' ? band.action : null
  return <Card as="section" aria-label={band.kind === 'attention' ? tx('Dikkat gerekiyor') : tx('Çalışan yedekleme')} tone={band.kind === 'attention' ? 'danger' : 'default'} className="space-y-2">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <p className="min-w-0 font-medium text-foreground">{band.text}</p>
      <div className="flex flex-wrap items-center gap-2">
        {action === 'runNow' && <Button className={mutating} disabled={run.isPending || run.blocked} onClick={() => { setError(null); void run.run(row.job.id).then(result => { if (result) setStarted(result.id) }).catch(setError) }}>{tx('Şimdi yedekle')}</Button>}
        {action === 'checkComputer' && <Link className={buttonVariants({ className: mutating })} to={`${base}/agents/${row.job.agentId}`}>{tx('Bilgisayarı kontrol et')}</Link>}
        {action === 'manageStorage' && <Link className={buttonVariants({ className: mutating })} to={`${base}/storage`}>{tx('Depolamayı yönet')}</Link>}
        {action === 'retryRestore' && row.lastSuccessId && <Link className={buttonVariants({ className: mutating })} to={`${base}/backup-runs/${row.lastSuccessId}/restore`}>{tx('Yeniden dene')}</Link>}
        <Link className={buttonVariants({ variant: 'outline' })} to={`${base}/backup-jobs/${row.job.id}`}>{tx('Ayrıntıyı gör')}</Link>
      </div>
    </div>
    {started && <p className="text-sm">{tx('Yedekleme denemesi başlatıldı')} · <Link className={linkClass} to={`${base}/backup-runs/${started}`}>{tx('Denemeyi aç')}</Link></p>}
    {error !== null && <ErrorNotice title={tx('İşlem tamamlanamadı')} error={error} />}
  </Card>
}

function protectionColumns(base: string, large: boolean): Column<ProtectionRow>[] {
  const columns: Column<ProtectionRow>[] = [
    { key: 'name', header: tx('İş'), card: 'title', wrap: true, render: ({ job }) => <div>
      <Link className={`break-words ${linkClass}`} to={`${base}/backup-jobs/${job.id}`}>{job.name}</Link>
      <p className="text-sm text-muted-foreground">{job.configuration.database}</p>
    </div> },
    { key: 'days', header: tx('Son 14 gün'), selfLabeled: true, render: row => {
      const day = lastSucceededDay(row.days)
      return <div className="space-y-1">
        <ProtectionStrip days={row.days} jobName={row.job.name} />
        <p className="text-sm text-muted-foreground">{tx('Son başarılı')}: {day ? formatDay(day) : row.hasSucceeded ? tx('14 günden önce') : '-'}</p>
      </div>
    } },
    { key: 'status', header: tx('Durum'), card: 'status', render: row => <div className="space-y-0.5">
      <StatusBadge variant={variantOf[jobStatusLevel[row.status]]}>{jobStatusLabel(row.status, row.percent)}</StatusBadge>
      {row.note && <p className="text-sm text-muted-foreground">{row.note}</p>}
    </div> },
  ]
  if (!large) return columns
  return [...columns, { key: 'restore', header: tx('İşlemler'), card: 'actions', render: ({ job, lastSuccessId }) => lastSuccessId
    ? <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={`${base}/backup-runs/${lastSuccessId}/restore`} aria-label={actionName(tx("Geri yükle"), job.name)}>{tx('Geri yükle')}</Link>
    : <div className="flex items-center gap-2"><Button className={mutating} variant="outline" disabled aria-label={actionName(tx("Geri yükle"), job.name)}>{tx('Geri yükle')}</Button><span className="text-sm text-muted-foreground">{tx('henüz yedek yok')}</span></div> }]
}

function RevokedJobs({ rows, base }: { rows: ProtectionRow[]; base: string }) {
  const columns: Column<ProtectionRow>[] = [
    { key: 'name', header: tx('İş'), card: 'title', wrap: true, render: ({ job }) => <div>
      <Link className={`break-words ${linkClass}`} to={`${base}/backup-jobs/${job.id}`}>{job.name}</Link>
      <p className="text-sm text-muted-foreground">{job.agentName ?? tx('Adsız bilgisayar')} · {job.configuration.database}</p>
    </div> },
    { key: 'status', header: tx('Durum'), card: 'status', render: () => <StatusBadge variant={variantOf[jobStatusLevel.revoked]}>{jobStatusLabel('revoked')}</StatusBadge> },
  ]
  return <Section title={tx('Bilgisayarı iptal edilmiş işler')} headingLevel={3}>
    <DataTable rows={rows} columns={columns} keyExtractor={row => row.job.id} caption={tx('Bilgisayarı iptal edilmiş işler')} emptyMessage="" />
  </Section>
}

function ProtectedData({ rows, revokedRows, agents, base }: { rows: ProtectionRow[]; revokedRows: ProtectionRow[]; agents: Protection['agents']; base: string }) {
  const large = useLargeScreen()
  const columns = protectionColumns(base, large)
  const groups = new Map<string, ProtectionRow[]>()
  for (const row of rows) groups.set(row.job.agentId, [...groups.get(row.job.agentId) ?? [], row])
  return <Section title={tx('Korunan veriler')}>
    <div className="space-y-6">
      {rows.length === 0
        ? <DataTable rows={[]} columns={columns} keyExtractor={row => row.job.id} caption={tx('Korunan veriler')} emptyMessage={tx('Korunan verileriniz burada görünecek.')} />
        : [...groups].map(([agentId, items]) => {
          const connectivity = agents.find(agent => agent.agentId === agentId)?.connectivity ?? 'unknown'
          const name = items[0]!.job.agentName ?? agentId
          const sorted = items.toSorted((a, b) => Number(b.baseStatus === 'attention') - Number(a.baseStatus === 'attention') || a.score - b.score || a.job.name.localeCompare(b.job.name))
          return <Section key={agentId} title={name} headingLevel={3} actions={<StatusBadge status={connectivity} />}>
            <DataTable rows={sorted} columns={columns} keyExtractor={row => row.job.id} caption={tx('Korunan veriler · {0}', { '0': name })} emptyMessage="" />
          </Section>
        })}
      {revokedRows.length > 0 && <RevokedJobs rows={revokedRows} base={base} />}
    </div>
  </Section>
}

function Steps({ p, base }: { p: Protection; base: string }) {
  const steps = [
    { done: p.agents.length > 0, label: tx('Yedekleme bilgisayarı ekleyin'), to: `${base}/first-backup` },
    { done: p.rows.length > 0, label: tx('Yedeklenecek veriyi seçin'), to: `${base}/first-backup` },
    { done: p.hasSucceededEver, label: tx('İlk yedeğinizi alın'), to: `${base}/backup-jobs` },
    { done: p.hasRestoreTrial, label: tx('Yedeği geri yükleyerek deneyin'), to: `${base}/backup-runs?status=Succeeded` },
  ]
  const current = steps.findIndex(step => !step.done)
  return <Section title={tx('Başlangıç adımları')}>
    <Card as="ol" padding="none" className="divide-y divide-border">{steps.map((step, index) => <li key={step.label} aria-current={index === current ? 'step' : undefined} className="flex flex-wrap items-center justify-between gap-3 px-4 py-3">
      <span className="flex items-center gap-2">{step.done ? <Check aria-hidden="true" className="size-4 text-success" /> : <Circle aria-hidden="true" className="size-4 text-muted-foreground" />}
        <span className={step.done ? 'text-muted-foreground' : 'font-medium text-foreground'}>{step.label}</span>{step.done && <span className="sr-only">{tx('Tamamlandı')}</span>}</span>
      {index === current && <Link className={buttonVariants({ className: mutating })} to={step.to}>{tx('Başla')}</Link>}
    </li>)}</Card>
  </Section>
}

function StorageCard({ p, base }: { p: Protection; base: string }) {
  const quota = p.quota
  const limited = quota && !quota.unlimited && quota.limitBytes != null && quota.limitBytes > 0
  const percent = limited ? (quota.usedBytes / quota.limitBytes!) * 100 : null
  return <Section title={tx('Depolama')} actions={<Link className={linkClass} to={`${base}/storage`}>{tx('Yönet')}</Link>}>
    <p className="text-lg font-semibold tabular-nums text-foreground">{formatBytes(p.dashboard?.artifacts.sizeBytes ?? 0)}</p>
    {limited && <div className="mt-2 space-y-1">
      <ProgressBar label={tx('Kota kullanımı')} value={percent} valueText={`${Math.round(percent!)}%`} tone={quota.state === 'Normal' ? 'primary' : 'warning'} />
      <p className="text-sm text-muted-foreground">{tx('Kota: {0}', { '0': formatBytes(quota.limitBytes!) })}</p>
    </div>}
  </Section>
}

function NextCard({ p, base }: { p: Protection; base: string }) {
  const revoked = new Set(p.revokedRows.map(row => row.job.id))
  const upcoming = (p.dashboard?.upcomingJobs ?? []).filter(job => job.schedule?.nextOccurrenceAt && !revoked.has(job.id))
    .toSorted((a, b) => a.schedule!.nextOccurrenceAt!.localeCompare(b.schedule!.nextOccurrenceAt!))[0]
  const last = p.lastSuccess
  return <Section title={tx('Sıradaki ve son yedek')}><dl className="space-y-2 text-sm">
    <div><dt className="text-muted-foreground">{tx('Sıradaki')}</dt><dd>{upcoming ? <><Link className={linkClass} to={`${base}/backup-jobs/${upcoming.id}`}>{upcoming.name}</Link> · {formatDateTime(upcoming.schedule!.nextOccurrenceAt)}</> : tx('Etkin zamanlama yok.')}</dd></div>
    <div><dt className="text-muted-foreground">{tx('Son başarılı yedek')}</dt><dd>{last ? <><Link className={linkClass} to={`${base}/backup-runs/${last.id}`}>{last.jobName}</Link> · <RelativeTime value={last.completedAt ?? last.createdAt} /></> : '-'}</dd></div>
  </dl></Section>
}

function ActivityCard({ runs, base }: { runs: BackupRun[]; base: string }) {
  const columns: Column<BackupRun>[] = [
    { key: 'job', header: tx('İş'), card: 'title', wrap: true, render: run => <Link className={linkClass} to={`${base}/backup-runs/${run.id}`}>{run.jobName}</Link> },
    { key: 'status', header: tx('Durum'), card: 'status', render: run => <StatusBadge status={run.status} /> },
    { key: 'when', header: tx('Zaman'), wrap: true, render: run => <><RelativeTime value={run.startedAt ?? run.createdAt} />{run.reasonCode || run.status === 'RetryPending' || run.status === 'CancellationRequested' ? <> · {runNote(run)}</> : null}</> },
  ]
  return <Section title={tx('Son etkinlik')} actions={<Link className={linkClass} to={`${base}/backup-runs`}>{tx('Tüm geçmiş')}</Link>}>
    <DataTable rows={runs.slice(0, 4)} columns={columns} keyExtractor={run => run.id} caption={tx('Son etkinlik')} emptyMessage={tx('Henüz yedekleme kaydı yok.')} />
  </Section>
}

export function DashboardPage() {
  useLanguage()
  const { tenantId } = useTenant()
  const base = `/tenants/${tenantId}`
  const p = useProtection(tenantId)
  const access = usePlanAccess()
  const counts = countRows(p.rows)
  const badge = badgeView[headerBadge(p.rows)]()
  const band = pickBand(p.rows)
  const empty = p.rows.length === 0
  return <>
    <PageHeader title={tx('Ana sayfa')}
      meta={!p.isPending && !p.error && <StatusBadge variant={variantOf[badge.level]}>{badge.text}</StatusBadge>}
      
      actions={<>
        <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={`${base}/backup-runs?status=Succeeded`}>{tx('Geri yükle')}</Link>
        <Link className={buttonVariants({ className: mutating })} to={`${base}/backup-jobs/new`}><Plus aria-hidden="true" className="size-4" />{tx('Yedekleme işi oluştur')}</Link>
      </>} />
    <PlanAccessNotice access={access} />
    <QueryState isPending={p.isPending} error={p.error} onRetry={p.refetch}>
      <div className="space-y-6">
        {band && <AttentionBand band={band} base={base} />}
        {!empty && <div className="grid items-start gap-4 sm:grid-cols-3">
          <KpiCard icon={ShieldCheck} to={`${base}/backup-jobs?status=current`} label={tx('Korunan veriler')} value={counts.total} hint={tx('{0} güncel', { '0': counts.current })} />
          <KpiCard icon={AlertTriangle} to={`${base}/backup-jobs?status=attention`} label={tx('Dikkat gerekiyor')} value={counts.attention} />
          <KpiCard icon={Clock} to={`${base}/backup-jobs?status=first`} label={tx('İlk yedek bekliyor')} value={counts.first} />
        </div>}
        {empty && <Steps p={p} base={base} />}
        <ProtectedData rows={p.rows} revokedRows={p.revokedRows} agents={p.agents} base={base} />
        <div className="grid gap-6 md:grid-cols-2">
          {!empty && <NextCard p={p} base={base} />}
          <StorageCard p={p} base={base} />
        </div>
        {!empty && <ActivityCard runs={p.dashboard?.recentRuns ?? []} base={base} />}
      </div>
    </QueryState>
  </>
}
