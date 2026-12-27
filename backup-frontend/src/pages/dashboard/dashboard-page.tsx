import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { Check, CheckCircle2, ChevronRight, Circle, Database, Plus, ShieldCheck } from 'lucide-react'
import { DataTable } from '@/components/data/data-table'
import { KpiCard } from '@/components/data/kpi-card'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { ProgressBar } from '@/components/data/progress-bar'
import { Button } from '@/components/ui/button'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Card } from '@/components/ui/card'
import { StatusBadge, type StatusBadgeVariant } from '@/components/ui/status-badge'
import { buttonVariants } from '@/components/ui/button-variants'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { useRunBackupJob } from '@/features/backup-jobs/hooks'
import { jobStatusLabel, jobStatusLevel } from '@/features/backup-jobs/job-status'
import { type Badge, type Band, countRows, headerBadge, pickBand, type ProtectionRow } from '@/features/dashboard/protection'
import { getBackups } from '@/features/backups/api'
import { backupQueryKeys } from '@/features/backups/hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import { usePlanAccess } from '@/features/subscription/plan-access'
import { PlanAccessNotice } from '@/features/subscription/plan-access-notice'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatBytes, formatDateTime, formatPercent } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import type { StatusLevel } from '@/lib/status'
import { ProtectionLegend, ProtectionStrip } from './protection-strip'
import { useProtection } from './use-protection'
import { SkippedFilesBadge } from '@/features/backups/skipped-files'
import { useClientTable } from '@/features/lists/use-client-table'
import { foldSearch } from '@/features/lists/fold-search'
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

function runNote(run: { reasonCode?: string | null; status: string }): string {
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
        {action === 'runNow' && <Button variant="outline" className={mutating} disabled={run.isPending || run.blocked} onClick={() => { setError(null); void run.run(row.job.id).then(result => { if (result) setStarted(result.id) }).catch(setError) }}>{tx('Şimdi yedekle')}</Button>}
        {action === 'checkComputer' && <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={`${base}/agents/${row.job.agentId}`}>{tx('Bilgisayarı kontrol et')}</Link>}
        {action === 'manageStorage' && <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={`${base}/storage`}>{tx('Depolamayı yönet')}</Link>}
        {action === 'retryRestore' && row.lastSuccessId && <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={`${base}/backup-runs/${row.lastSuccessId}/restore`}>{tx('Yeniden dene')}</Link>}
        <Link className={buttonVariants({ variant: 'outline' })} to={`${base}/backup-jobs/${row.job.id}`}>{tx('Ayrıntıyı gör')}</Link>
      </div>
    </div>
    {started && <p className="text-sm">{tx('Yedekleme denemesi başlatıldı')} · <Link className={linkClass} to={`${base}/backup-runs/${started}`}>{tx('Denemeyi aç')}</Link></p>}
    {error !== null && <ErrorNotice title={tx('İşlem tamamlanamadı')} error={error} />}
  </Card>
}

const EXPANDED_RUNS = 5

function JobRuns({ jobId, jobName, base }: { jobId: string; jobName: string; base: string }) {
  const { tenantId } = useTenant()
  const filters = { jobId, page: 1, pageSize: EXPANDED_RUNS }
  const runs = useQuery({ queryKey: backupQueryKeys.list(tenantId, filters), queryFn: ({ signal }) => getBackups(tenantId, filters, signal) })
  if (runs.isPending) return <p role="status" className="text-sm text-muted-foreground">{tx('Yedeklemeler yükleniyor…')}</p>
  if (runs.error) return <ErrorNotice title={tx('{0} yedeklemeleri alınamadı', { '0': jobName })} error={runs.error} onRetry={() => void runs.refetch()} />
  if (!runs.data?.items.length) return <p className="text-sm text-muted-foreground">{tx('Bu iş için henüz yedekleme kaydı yok.')}</p>
  return <div className="space-y-2">
    <h3 className="text-sm font-medium text-foreground">{tx('Son yedeklemeler')}</h3>
    <ul aria-label={tx('{0} son yedeklemeleri', { '0': jobName })} className="divide-y divide-border">
      {runs.data.items.map(run => <li key={run.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 py-1.5 text-sm">
        <span className="inline-flex flex-wrap items-center gap-1"><StatusBadge status={run.status} /><SkippedFilesBadge skipped={run.skippedFiles} /></span>
        <Link className={linkClass} to={`${base}/backup-runs/${run.id}`}>{formatDateTime(run.startedAt ?? run.createdAt)}</Link>
        {run.reasonCode && <span className="text-muted-foreground">{runNote(run)}</span>}
      </li>)}
    </ul>
  </div>
}

function JobsTable({ rows, agents, base }: { rows: ProtectionRow[]; agents: Protection['agents']; base: string }) {
  const [expanded, setExpanded] = useState<string | null>(null)
  const large = useLargeScreen()
  const [params, setParams] = useSearchParams()
  const search = params.get('q') ?? ''
  const status = params.get('status') ?? ''
  const update = (key: string, value: string) => { const next = new URLSearchParams(params); if (value) next.set(key, value); else next.delete(key); setParams(next, { replace: true }) }
  const clearFilters = () => { const next = new URLSearchParams(params); next.delete('q'); next.delete('status'); setParams(next, { replace: true }) }
  const filtering = search !== '' || status !== ''
  const matchesStatus = (row: ProtectionRow) => status === '' ? true
    : status === 'attention' ? row.baseStatus === 'attention'
    : status === 'first' ? !row.hasSucceeded
    : row.baseStatus === 'current'
  const needle = foldSearch(search.trim())
  const filtered = rows.filter(row => matchesStatus(row)
    && foldSearch(`${row.job.name} ${row.job.configuration.database} ${row.job.agentName ?? ''}`).includes(needle))
  const table = useClientTable<ProtectionRow, 'name' | 'status'>({
    rows: filtered,
    searchText: () => '',
    sortValue: (row, key) => key === 'name' ? row.job.name : row.baseStatus,
    first: { name: 'asc', status: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<ProtectionRow>[] = [
    { key: 'name', header: tx('İş'), card: 'title', wrap: true, sortable: true, render: ({ job }) => <div className="flex min-w-60 items-center gap-1">
      {large && <Button type="button" variant="ghost" size="icon" className="shrink-0" aria-expanded={expanded === job.id}
        aria-label={expanded === job.id ? tx('{0} ayrıntısını kapat', { '0': job.name }) : tx('{0} ayrıntısını aç', { '0': job.name })}
        onClick={() => setExpanded(current => current === job.id ? null : job.id)}>
        <ChevronRight aria-hidden="true" className={`size-4 transition-transform${expanded === job.id ? ' rotate-90' : ''}`} />
      </Button>}
      <Link className={`break-words ${linkClass}`} to={`${base}/backup-jobs/${job.id}`}>{job.name}</Link>
    </div> },
    { key: 'days', header: tx('Son 14 gün'), selfLabeled: true, render: row => <ProtectionStrip days={row.days} jobName={row.job.name} /> },
    { key: 'status', header: tx('Durum'), card: 'status', wrap: true, sortable: true, render: row => <div title={row.note ?? undefined}>
      <span className="inline-flex flex-wrap items-center gap-1"><StatusBadge className="whitespace-nowrap" variant={variantOf[jobStatusLevel[row.status]]}>{jobStatusLabel(row.status, row.percent)}</StatusBadge><SkippedFilesBadge skipped={row.job.lastRun?.status === 'Succeeded' ? row.skippedFiles : null} /></span>
    </div> },
  ]
  return <Section flush title={tx('Korunan veriler')}>
    <DataTable
      rows={table.items}
      columns={columns}
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'status', dir) }}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Yedekleme işi sayfaları') }}
      keyExtractor={row => row.job.id}
      caption={tx('Yedekleme işleri')}
      emptyMessage={tx('Korunan verileriniz burada görünecek.')}
      noResultsMessage={tx('Filtrelere uygun iş bulunamadı.')}
      filtering={filtering}
      onClearFilters={filtering ? clearFilters : undefined}
      toolbar={{
        search: { value: search, onChange: value => update('q', value), label: tx('İşlerde ara'), placeholder: tx('İş, veritabanı veya bilgisayar') },
        facets: [{ key: 'status', label: tx('Durum'), value: status, options: [
          { value: '', label: tx('Tümü') },
          { value: 'attention', label: tx('Dikkat gerekiyor') },
          { value: 'first', label: tx('İlk yedek bekliyor') },
          { value: 'current', label: tx('Güncel') },
        ], onChange: value => update('status', value) }],
        onClear: clearFilters,
        trailing: <ProtectionLegend />,
      }}
      rowActions={row => <>
        {row.lastSuccessId
          ? <DropdownMenuItem render={<Link to={`${base}/backup-runs/${row.lastSuccessId}/restore`} aria-label={actionName(tx('Geri yükle'), row.job.name)} />}>{tx('Geri yükle')}</DropdownMenuItem>
          : <DropdownMenuItem disabled><span>{tx('Geri yükle')}</span><span className="text-xs text-muted-foreground">{tx('henüz yedek yok')}</span></DropdownMenuItem>}
        <DropdownMenuItem render={<Link to={`${base}/backup-jobs/${row.job.id}`} />}>{tx('Ayrıntıyı gör')}</DropdownMenuItem>
      </>}
      rowActionsLabel={row => row.job.name}
      expansion={{
        isExpanded: row => expanded === row.job.id,
        render: row => <div className="space-y-2">
          <div className="flex items-center gap-2 text-sm text-muted-foreground">
            <span>{row.job.agentName ?? tx('Adsız bilgisayar')}</span>
            <StatusBadge status={agents.find(agent => agent.agentId === row.job.agentId)?.connectivity ?? 'unknown'} />
          </div>
          <JobRuns jobId={row.job.id} jobName={row.job.name} base={base} />
        </div>,
      }}
    />
  </Section>
}

function RevokedJobs({ rows, base }: { rows: ProtectionRow[]; base: string }) {
  const table = useClientTable<ProtectionRow, 'name' | 'status'>({
    rows,
    searchText: row => `${row.job.name} ${row.job.agentName ?? ''} ${row.job.configuration.database}`,
    sortValue: (row, key) => key === 'name' ? row.job.name : row.baseStatus,
    first: { name: 'asc', status: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<ProtectionRow>[] = [
    { key: 'name', header: tx('İş'), card: 'title', wrap: true, sortable: true, render: ({ job }) => <div>
      <Link className={`break-words ${linkClass}`} to={`${base}/backup-jobs/${job.id}`}>{job.name}</Link>
      <p className="text-sm text-muted-foreground">{job.agentName ?? tx('Adsız bilgisayar')} · {job.configuration.database}</p>
    </div> },
    { key: 'status', header: tx('Durum'), card: 'status', sortable: true, render: () => <StatusBadge variant={variantOf[jobStatusLevel.revoked]}>{jobStatusLabel('revoked')}</StatusBadge> },
  ]
  return <Section flush title={tx('Bilgisayarı iptal edilmiş işler')} headingLevel={3}>
    <DataTable exception="few-rows-one-field" rows={table.items} columns={columns} keyExtractor={row => row.job.id} caption={tx('Bilgisayarı iptal edilmiş işler')} emptyMessage=""
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'status', dir) }}
      toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('İş ara'), placeholder: tx('İş, bilgisayar veya veritabanı') }, onClear: () => table.setSearch('') }}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('İptal edilmiş iş sayfaları') }} />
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
    <ol className="divide-y divide-border">{steps.map((step, index) => <li key={step.label} aria-current={index === current ? 'step' : undefined} className="flex flex-wrap items-center justify-between gap-3 py-3 first:pt-0 last:pb-0">
      <span className="flex items-center gap-2">{step.done ? <Check aria-hidden="true" className="size-4 text-success" /> : <Circle aria-hidden="true" className="size-4 text-muted-foreground" />}
        <span className={step.done ? 'text-muted-foreground' : 'font-medium text-foreground'}>{step.label}</span>{step.done && <span className="sr-only">{tx('Tamamlandı')}</span>}</span>
      {index === current && <Link className={buttonVariants({ variant: 'outline', className: mutating })} to={step.to}>{tx('Başla')}</Link>}
    </li>)}</ol>
  </Section>
}

function StorageCard({ p, base }: { p: Protection; base: string }) {
  const quota = p.quota
  const limited = quota && !quota.unlimited && quota.limitBytes != null && quota.limitBytes > 0
  const percent = limited ? (quota.usedBytes / quota.limitBytes!) * 100 : null
  const used = formatBytes(quota?.usedBytes ?? p.dashboard?.artifacts.sizeBytes)
  const capacity = limited ? formatBytes(quota.limitBytes!) : tx('Sınırsız')
  return <Section title={tx('Depolama')} actions={<Link className={`${linkClass} leading-7`} to={`${base}/storage`}>{tx('Yönet')}</Link>}>
    <p className="text-lg font-semibold tabular-nums text-foreground">{used} / {capacity}</p>
    {quota?.plan && <p className="text-sm text-muted-foreground">{tx('Plan')}: {quota.plan.name}</p>}
    {limited && <div className="mt-2 space-y-1">
      <ProgressBar label={tx('Kota kullanımı')} value={percent} valueText={formatPercent(percent, { maximumFractionDigits: 0 })} tone={quota.state === 'Normal' ? 'primary' : 'warning'} />
    </div>}
  </Section>
}

function NextCard({ p, base }: { p: Protection; base: string }) {
  const revoked = new Set(p.revokedRows.map(row => row.job.id))
  const upcoming = (p.dashboard?.upcomingJobs ?? []).filter(job => job.nextOccurrenceAt && !revoked.has(job.id))
    .toSorted((a, b) => a.nextOccurrenceAt!.localeCompare(b.nextOccurrenceAt!))[0]
  const last = p.lastSuccess
  return <Section title={tx('Sıradaki ve son yedek')}><dl className="space-y-2 text-sm">
    <div><dt className="text-muted-foreground">{tx('Sıradaki')}</dt><dd>{upcoming ? <><Link className={linkClass} to={`${base}/backup-jobs/${upcoming.id}`}>{upcoming.name}</Link> · {formatDateTime(upcoming.nextOccurrenceAt)}</> : tx('Etkin zamanlama yok.')}</dd></div>
    <div><dt className="text-muted-foreground">{tx('Son başarılı yedek')}</dt><dd>{last ? <><Link className={linkClass} to={`${base}/backup-runs/${last.id}`}>{last.jobName}</Link> · {formatDateTime(last.completedAt ?? last.createdAt)}</> : '-'}</dd></div>
  </dl></Section>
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
  const recentSucceeded = p.dashboard?.runs.succeededLast24Hours ?? 0
  const recentFailed = p.dashboard?.runs.failedLast24Hours ?? 0
  const offline = p.agents.filter(agent => agent.connectivity === 'offline').length
  const healthLine = !p.isPending && !p.error && <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm text-muted-foreground">
    <StatusBadge variant={variantOf[badge.level]}>{badge.text}</StatusBadge>
    <span>{tx('{0} iş · {1} bilgisayar', { '0': p.rows.length, '1': p.agents.length })}</span>
    {p.dashboard && <span>· {tx('Son 24 saatte {0} başarılı, {1} başarısız', { '0': recentSucceeded, '1': recentFailed })}</span>}
  </div>
  return <>
    <PageHeader title={tx('Ana sayfa')} meta={healthLine}
      actions={<Link className={buttonVariants({ className: mutating })} to={`${base}/backup-jobs/new`}><Plus aria-hidden="true" className="size-4" />{tx('Yeni yedekleme işi')}</Link>} />
    <PlanAccessNotice access={access} />
    <QueryState isPending={p.isPending} error={p.error} onRetry={p.refetch}>
      <div className="space-y-6">
        {band && <AttentionBand band={band} base={base} />}
        {!empty && <Card padding="none" className="grid divide-y divide-border sm:grid-cols-3 sm:divide-x sm:divide-y-0">
          <KpiCard bare icon={ShieldCheck} label={tx('Korunan bilgisayar')} value={p.agents.length} hint={offline > 0 ? tx('{0} çevrimdışı', { '0': offline }) : tx('Tümü çevrimiçi')} />
          <KpiCard bare icon={Database} label={tx('Etkin yedekleme işi')} value={p.rows.length} hint={tx('{0} dikkat gerektiriyor', { '0': counts.attention })} />
          <KpiCard bare icon={CheckCircle2} label={tx('Son 24 saatte başarılı')} value={recentSucceeded} hint={tx('{0} başarısız', { '0': recentFailed })} />
        </Card>}
        <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_20rem]">
          <div className="space-y-6">
            {empty && <Steps p={p} base={base} />}
            <JobsTable rows={p.rows} agents={p.agents} base={base} />
            {p.revokedRows.length > 0 && <RevokedJobs rows={p.revokedRows} base={base} />}
          </div>
          <div className="space-y-6">
            {!empty && <NextCard p={p} base={base} />}
            <StorageCard p={p} base={base} />
          </div>
        </div>
      </div>
    </QueryState>
  </>
}
