import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useLocation, useParams } from 'react-router-dom'
import { oneOf, useUrlParams } from '@/features/lists/url-params'
import { QueryState } from '@/components/data/query-state'
import { ProgressBar } from '@/components/data/progress-bar'
import { RelativeTime } from '@/components/data/relative-time'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { useClientTable } from '@/features/lists/use-client-table'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { EmptyState } from '@/components/ui/empty-state'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { StatusBadge } from '@/components/ui/status-badge'
import { PageHeader } from '@/components/ui/page-header'
import { Fact, Facts, Section, SettingRow } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { useAgents } from '@/features/agents/hooks'
import { useArtifact } from '@/features/artifacts/hooks'
import { getBackupJob } from '@/features/backup-jobs/api'
import { backupJobQueryKeys } from '@/features/backup-jobs/hooks'
import { formatInstantWithSeconds, fullScheduleTimeZone } from '@/features/restores/chain-moment'
import { restoreTitle, sourceBackupLabel, useSourceDatabaseName } from '@/features/restores/source-backup'
import { useCancelRestore, useRestore } from '@/features/restores/hooks'
import { RestoreStatusCard } from '@/features/restores/restore-status-card'
import { canCancelRestore, databaseStateLabel, isActiveRestore, precheckLabel, verificationCheckLabel, restoreModeLabel, restoreProgressPercent, restoreStageLabel, safeRestoreCode, targetStateDescription, targetStateLabel, technicalChecks, dedupeChecks, checkResultLabel, restoreWarningText } from '@/features/restores/presentation'
import type { RestorePrefill, RestoreStatus, RestoreView } from '@/features/restores/types'
import { useTenant } from '@/features/tenancy/use-tenant'
import { formatDateTime, formatDuration, formatPercent } from '@/lib/format'
import { actionLabel, describeFailure } from '@/lib/api/failure-messages'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useVisibleTab } from '@/hooks/use-visible-tab'
import { statusLabel } from '@/lib/status'

function RestoreProgress({ stage, percent: rawPercent, at, label, status }: { stage: string | null; percent: number | null; at: string | null; label: string; status: RestoreStatus }) {
  useLanguage()
  const percent = restoreProgressPercent(rawPercent)
  const tone = status === 'Failed' || status === 'AgentLost' ? 'error' : status === 'Cancelled' ? 'warning' : undefined
  return <div className="space-y-2">
    <div className="flex flex-wrap items-baseline justify-between gap-x-4">
      <p className="text-sm">{restoreStageLabel(stage)} · {percent == null ? tx('Yüzde bildirilmedi') : formatPercent(percent)}</p>
      <p className="text-xs text-muted-foreground">{tx("Son bildirim:")}{' '}<RelativeTime value={at} /></p>
    </div>
    <ProgressBar label={label} value={percent} tone={tone} />
  </div>
}

const tabValues = ['summary', 'details', 'attempts', 'parts', 'checks'] as const
const ACTIVE_POLL_INTERVAL_MS = 5000

const yesNo = (value?: boolean) => value ? tx('Evet') : tx('Hayır')

function failedPart(restore: RestoreView | undefined, fallback: string) {
  const parts = restore?.result?.parts ?? []
  const part = parts.length > 1 ? parts.find((item) => item.outcome === 'Failed') : undefined
  if (!part) return undefined
  const reason = part.failureCode ? describeFailure(part.failureCode, 'restore').what : fallback
  return tx('{0}. parça ({1}): {2}', { '0': part.ordinal, '1': statusLabel('backupType', part.backupType), '2': reason || fallback })
}

type RestorePartRow = { ordinal: number; backupType: string; outcome: string; failureCode?: string | null }
type RestorePartSortKey = 'ordinal' | 'backupType' | 'outcome'

function RestorePartsTable({ parts, backupDate }: { parts: readonly RestorePartRow[]; backupDate: string | null | undefined }) {
  useLanguage()
  const [outcome, setOutcome] = useState('')
  const outcomes = [...new Set(parts.map(part => part.outcome))]
  const table = useClientTable<RestorePartRow, RestorePartSortKey>({
    rows: parts,
    searchText: part => [tx('{0}. parça', { '0': part.ordinal }), statusLabel('backupType', part.backupType), statusLabel('restorePartOutcome', part.outcome)].join(' '),
    sortValue: (part, key) => key === 'ordinal' ? part.ordinal : key === 'backupType' ? statusLabel('backupType', part.backupType) : statusLabel('restorePartOutcome', part.outcome),
    first: { ordinal: 'asc', backupType: 'asc', outcome: 'asc' },
    defaultSort: { key: 'ordinal', dir: 'asc' },
    filter: outcome ? part => part.outcome === outcome : undefined,
  })
  const clear = () => {
    table.setSearch('')
    setOutcome('')
  }
  const columns: Column<RestorePartRow>[] = [
    { key: 'ordinal', header: tx('Parça'), sortable: true, width: 'w-28', render: part => tx('{0}. parça', { '0': part.ordinal }) },
    { key: 'backupType', header: tx('Yedek türü'), sortable: true, render: part => statusLabel('backupType', part.backupType) },
    { key: 'outcome', header: tx('Sonuç'), sortable: true, render: part => <StatusBadge domain="restorePartOutcome" status={part.outcome} /> },
    { key: 'reason', header: tx('Neden'), wrap: true, render: part => part.outcome === 'Failed' ? (part.failureCode ? describeFailure(part.failureCode, 'restore').what : tx('Bu parça uygulanamadı.')) : '-' },
  ]
  const outcomeFacet: DataTableFacet = { key: 'outcome', label: tx('Sonuç'), value: outcome, onChange: setOutcome, options: [{ value: '', label: tx('Tüm sonuçlar') }, ...outcomes.map(value => ({ value, label: statusLabel('restorePartOutcome', value) }))] }
  return <DataTable
    rows={table.items}
    columns={columns}
    keyExtractor={part => String(part.ordinal)}
    caption={tx('Uygulanan parçalar')}
    sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as RestorePartSortKey, dir) }}
    toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Ara'), placeholder: tx('Parça, tür veya sonuç') }, facets: [outcomeFacet], extra: backupDate ? <p className="text-sm text-muted-foreground">{tx('Yedek tarihi: {0}', { '0': formatDateTime(backupDate) })}</p> : undefined, active: table.filtering, onClear: clear }}
    emptyMessage={tx('Bu filtrelerle parça bulunamadı.')}
    onClearFilters={table.filtering ? clear : undefined}
    pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Parça sayfaları') }}
  />
}

function technicalItems(restore: RestoreView): TechnicalItem[] {
  const target = `${restore.target.host}${restore.target.port ? `:${restore.target.port}` : ''}`
  return [
    { label: tx('Geri yükleme kimliği'), value: restore.id },
    ...(restore.purpose === 'Verification' ? [{ label: tx('Geçici veritabanı'), value: restore.databaseName }] : []),
    { label: tx('Yedek dosyası kimliği'), value: restore.artifactId },
    { label: tx('Yedekleme bilgisayarı kimliği'), value: restore.agentId },
    { label: tx('Yedek kopyası kimliği'), value: restore.replicaId },
    ...(restore.target.host ? [{ label: tx('Hedef sunucu'), value: target }] : []),
    ...(restore.chainId ? [{ label: tx('Zincir kimliği'), value: restore.chainId }] : []),
    ...(restore.effectiveTargetTime ? [{ label: restore.status === 'Succeeded' ? tx('Geri yüklenen an (UTC)') : tx('Geri yükleme anı (UTC)'), value: restore.effectiveTargetTime }] : []),
    ...(restore.parts ?? []).filter(part => part.outcome === 'Failed' && part.firstLsn != null && part.lastLsn != null)
      .map(part => ({ label: tx('{0}. parça LSN aralığı', { '0': part.ordinal }), value: `${part.firstLsn} - ${part.lastLsn}` })),
    ...(restore.reason ? [{ label: tx('Sunucu mesajı'), value: restore.reason }] : []),
    ...(restore.targetState ? [{ label: tx('Hedef durumu kodu'), value: restore.targetState }] : []),
    { label: tx('Kaynak erişimi'), value: restore.sourceAccess === 'AgentLocal' ? tx('Yedekleme bilgisayarındaki kopya') : tx('Merkezi depolama') },
    { label: tx('Kopya koruması'), value: restore.replicaPinned ? tx('Geri yükleme için silmeye karşı korunuyor') : tx('Geri yükleme koruması sona erdi') },
    { label: tx('Oluşturulma'), value: formatDateTime(restore.createdAt) },
    ...(restore.cancellationRequestedAt ? [{ label: tx('İptal isteği'), value: formatDateTime(restore.cancellationRequestedAt) }] : []),
    { label: tx('Deneme sayısı'), value: String(restore.attempts.length) },
    ...(restore.purpose === 'Verification' ? (restore.result?.verification?.checks ?? []).filter(check => check.message).map(check => ({ label: verificationCheckLabel(check.checkId), value: check.message })) : []),
    ...(restore.cleanup?.reason && restore.cleanup.state !== 'Completed' ? [{ label: restore.cleanup.kind === 'RollbackCopy' ? tx('Rollback kopyası sunucu mesajı') : tx('Geçici Database sunucu mesajı'), value: restore.cleanup.reason }] : []),
    ...(restore.result ? technicalChecks(dedupeChecks(restore.result.preCheck ?? [])) : []),
    ...(restore.result?.warnings?.map((warning, index) => ({ label: index === 0 ? warning.code : `${warning.code} (${index + 1})`, value: restoreWarningText(warning) ?? (warning.message || safeRestoreCode(warning.code)) })) ?? []),
  ]
}

export function RestoreDetailPage() {
  useLanguage()
  const { id = '' } = useParams()
  const { tenantId } = useTenant()
  return <RestoreDetail key={`${tenantId}:${id}`} id={id} />
}
function RestoreDetail({ id }: { id: string }) {
  useLanguage()
  const large = useLargeScreen()
  const visible = useVisibleTab()
  const location = useLocation()
  const { tenantId } = useTenant()
  const query = useRestore(id)
  const cancel = useCancelRestore(id)
  const restore = query.data
  const agents = useAgents(tenantId, true, () => visible && restore && isActiveRestore(restore.status) ? ACTIVE_POLL_INTERVAL_MS : false)
  const fileRestore = restore?.options.files
  const artifact = useArtifact(tenantId, restore?.artifactId ?? '')
  const jobId = artifact.data?.jobId ?? ''
  const jobQuery = useQuery({
    queryKey: backupJobQueryKeys.detail(tenantId, jobId),
    queryFn: ({ signal }) => getBackupJob(tenantId, jobId, signal),
    enabled: Boolean(restore?.effectiveTargetTime && jobId),
  })
  const scheduleZone = fullScheduleTimeZone(jobQuery.data?.plan)
  const restoredMoment = restore?.effectiveTargetTime
    ? scheduleZone
      ? `${formatInstantWithSeconds(restore.effectiveTargetTime, scheduleZone)} · ${scheduleZone}`
      : formatInstantWithSeconds(restore.effectiveTargetTime, 'UTC')
    : undefined
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [notice, setNotice] = useState('')
  const { get, update } = useUrlParams()
  const tab = oneOf(get('tab'), tabValues) ?? 'summary'
  const mayCancel = Boolean(large && restore && canCancelRestore(restore.status, restore.cancellationRequestedAt))
  const agent = agents.data?.find((item) => item.agentId === restore?.agentId)
  const computer = agent?.hostName ?? tx('Yedekleme bilgisayarı bulunamadı')
  const agentOffline = Boolean(restore && isActiveRestore(restore.status) && agent?.connectivity === 'offline')
  const offlineSince = agent?.lastHeartbeatAt ?? agent?.lastSeenAt
  const { name: databaseOfBackup, createdAt: backupCreatedAt } = useSourceDatabaseName(restore)
  const sourceName = restore && sourceBackupLabel(databaseOfBackup, backupCreatedAt)
  const title = restore ? restoreTitle(restore, databaseOfBackup) : ''
  const failure = describeFailure(restore?.failureCode, 'restore')
  const partFailure = failedPart(restore, failure.what)
  const readyFolder = restore?.result?.warnings?.find(warning => warning.code === 'ready-restore')?.message
  const otherWarnings = restore?.result?.warnings?.filter(warning => warning.code !== 'ready-restore') ?? []
  const partRows: { ordinal: number; backupType: string; outcome: string; failureCode?: string | null }[] = restore?.result?.parts?.length ? restore.result.parts : restore?.parts ?? []
  const chainDescription = partRows.length === 1
    ? tx('Bu geri yükleme tek bir tam yedekten oluşur.')
    : partRows.length > 1
      ? tx('Bu geri yükleme {0} parçalı bir zincirden oluşur; parçalar sırayla uygulanır.', { '0': partRows.length })
      : undefined
  function failureControl(code: string | null | undefined, cancelled = false) {
    if (!large || !restore || (!code && !cancelled)) return undefined
    const kind = cancelled ? 'retry' : describeFailure(code, 'restore').actionKind
    if (!kind || kind === 'backupNow' || (kind !== 'checkComputer' && kind !== 'manageStorage' && !artifact.data?.runId)) return undefined
    const to = kind === 'checkComputer' ? `/tenants/${tenantId}/agents/${restore.agentId}` : kind === 'manageStorage' ? `/tenants/${tenantId}/storage` : `/tenants/${tenantId}/backup-runs/${artifact.data?.runId}/restore`
    const state = kind === 'retry' && !fileRestore && restore.purpose === 'Execution' ? { restorePrefill: { agentId: restore.agentId, target: restore.target, mode: restore.mode, databaseName: restore.databaseName } satisfies RestorePrefill } : undefined
    return <Link className={buttonVariants({ variant: 'outline' })} to={to} state={state}>{actionLabel(kind)}</Link>
  }
  const sourceJob = restore && artifact.data?.jobName
  async function confirmCancel() {
    if (!mayCancel || cancel.isPending) return
    setNotice('')
    try {
      const response = await cancel.mutateAsync()
      setConfirmOpen(false)
      setNotice(response.status === 'Cancelled' && !fileRestore ? tx('Geri yükleme iptal edildi. Hedef veritabanının durumunu ayrıca kontrol edin.') : tx('İptal isteği iletildi; yedekleme bilgisayarı sonucu bildirmeden geri yükleme iptal edilmiş sayılmaz.'))
    } catch {
    }
  }
  const source = restore && <SettingRow name={tx("Kaynak yedek")} value={<>
    <span className="flex flex-wrap items-center gap-x-2">
      {artifact.data?.runId ? <Link className={linkClass} to={`/tenants/${tenantId}/backup-runs/${artifact.data.runId}`}>{sourceName}</Link> : <span>{sourceName}</span>}
      {!fileRestore && artifact.data?.backupType && <span className="text-muted-foreground">· {statusLabel('backupType', artifact.data.backupType)}</span>}
      {sourceJob && <span className="text-muted-foreground">· {sourceJob}</span>}
    </span>
    {artifact.error && <p className="mt-1 text-sm text-muted-foreground">{tx("Yedek dosyasının ayrıntıları yüklenemedi; geri yükleme kaydı yine de kullanılabilir.")}</p>}
  </>} />
  return <div className="space-y-6">
    {!restore && <PageHeader title={tx("Geri yükleme")} crumbs={[{ label: tx('Geri yüklemeler'), to: `/tenants/${tenantId}/restores` }]} />}
    <QueryState isPending={query.isPending} error={query.error} notFound={{ backTo: `/tenants/${tenantId}/restores`, backLabel: tx("Geri yüklemeler") }} empty={!query.isPending && !restore} emptyState={<EmptyState message={tx("Bu geri yükleme bulunamadı. Geri yüklemeler listesinden yeniden seçin.")} action={<Link className={buttonVariants()} to={`/tenants/${tenantId}/restores`}>{tx("Geri yüklemeler")}</Link>} />} onRetry={() => void query.refetch()}>
      {restore && <>
        <PageHeader title={restore.purpose === 'Verification' ? title : `${restore.purpose === 'Precheck' ? tx('Geri yükleme ön kontrolü') : restore.purpose === 'Discovery' ? tx('Hedef veritabanı bulma') : tx('Geri yükleme')} · ${title}`}
          crumbs={[{ label: tx('Geri yüklemeler'), to: `/tenants/${tenantId}/restores` }, { label: title }]}
          description={fileRestore ? tx('Dosya / klasör geri yükleme') : undefined}
          meta={<><StatusBadge status={restore.status} /><span className="text-sm text-muted-foreground"><RelativeTime value={restore.createdAt} /></span></>}
          actions={mayCancel && <Button variant="destructive" disabled={cancel.isPending} onClick={() => { cancel.reset(); setConfirmOpen(true) }}>{tx("Geri yüklemeyi iptal et")}</Button>} />
        {notice && (isActiveRestore(restore.status) || restore.status === 'Cancelled') && !(restore.cancellationRequestedAt && isActiveRestore(restore.status)) && <Notice>{notice}</Notice>}
        {restore.cancellationRequestedAt && isActiveRestore(restore.status) && <Notice tone="warning">{fileRestore ? tx("İptal istendi; işlem henüz sona ermedi. Yedekleme bilgisayarının sonucu ve hedef dosyaların durumu bekleniyor.") : tx("İptal istendi; işlem henüz sona ermedi. Yedekleme bilgisayarının sonucu ve veritabanının durumu bekleniyor.")}</Notice>}
        {agentOffline && <Notice tone="warning" title={tx("Yedekleme bilgisayarı çevrimdışı")}>
          {offlineSince
            ? <p>{tx("{0} bilgisayarı çevrimdışı. Son iletişim:", { '0': computer })}{' '}{formatDateTime(offlineSince)} (<RelativeTime value={offlineSince} />)</p>
            : <p>{tx("{0} bilgisayarı çevrimdışı.", { '0': computer })}</p>}
        </Notice>}
        {['Failed', 'Cancelled', 'AgentLost'].includes(restore.status) && restore.purpose !== 'Verification' && <section aria-label={tx("Geri yükleme sonucu uyarısı")}><ErrorNotice
          title={fileRestore ? tx('Hedef dosyaları kontrol edin') : tx("Hedef veritabanını kontrol edin")}
          {...failure}
          {...(partFailure && restore.status === 'Failed' ? { what: partFailure } : {})}
          {...(restore.status === 'Failed' && restore.failureCode ? {} : { what: restore.status === 'AgentLost' ? tx('Yedekleme bilgisayarıyla bağlantı koptu.') : tx('Geri yükleme iptal edildi.') })}
          dataImpact={fileRestore ? tx('Başarısız veya iptal edilmiş işlemden sonra hedef dosyaları ve varsa korunan geri dönüş verilerini kontrol edin; elle müdahale gerekebilir.') : tx("Bu durum veritabanının sağlıklı olduğunu göstermez. Hedef veritabanının durumunu kontrol edin; elle müdahale gerekebilir.")}
          control={restore.status === 'Failed' ? failureControl(restore.failureCode) : restore.status === 'Cancelled' ? failureControl(null, true) : undefined} /></section>}
        <Tabs label={tx("Geri yükleme bölümleri")} idPrefix="restore" value={tab} onChange={value => update({ tab: value === 'summary' ? undefined : value }, { state: location.state })} items={[
          { value: 'summary', label: tx('Özet') }, { value: 'details', label: tx('Seçenekler') }, { value: 'attempts', label: tx('Denemeler') }, { value: 'parts', label: tx('Parçalar') }, { value: 'checks', label: tx('Doğrulama sonucu') },
        ]} />
        <div role="tabpanel" id={`restore-panel-${tab}`} aria-labelledby={`restore-tab-${tab}`} className="space-y-6">
          {tab === 'summary' && <>
            <RestoreStatusCard restore={restore}
              progress={<RestoreProgress stage={restore.progress.stage} percent={restore.progress.percent} at={restore.progress.at} status={restore.status} label={tx("Geri yükleme ilerlemesi")} />}
              targetState={restore.purpose !== 'Verification' && <SettingRow name={fileRestore ? tx('Hedef dosyaların durumu') : tx("Hedef veritabanının durumu")} value={<>
                <p><span className="font-medium">{targetStateLabel(restore.targetState, Boolean(fileRestore))}</span>
                  {restore.result && !fileRestore && databaseStateLabel(restore.result.databaseState) !== targetStateLabel(restore.targetState) && <span> · {tx("Veritabanı durumu:")}{' '}{databaseStateLabel(restore.result.databaseState)}</span>}</p>
                {!fileRestore && targetStateDescription(restore.targetState, restore.mode) && <p className="text-muted-foreground">{targetStateDescription(restore.targetState, restore.mode)}</p>}
              </>} />}>
              {source}
              {restoredMoment && <SettingRow name={restore.status === 'Succeeded' ? tx("Geri yüklenen an") : tx("Geri yükleme anı")} value={restoredMoment} />}
              {chainDescription && <SettingRow name={tx("Zincir")} value={chainDescription} />}
              <SettingRow name={tx("Yedekleme bilgisayarı")} value={<span className="flex flex-wrap gap-x-4">
                <span>{computer}</span>
                <span>{tx("Mod")}: {fileRestore ? restore.mode === 'ReplaceExistingDatabase' ? tx('Mevcut dosyaların üzerine yazmaya izin ver') : tx('Mevcut dosyaların üzerine yazılmaz') : restoreModeLabel(restore.mode)}</span>
              </span>} />
              <SettingRow name={tx("Zaman")} value={<span className="flex flex-wrap gap-x-4">
                <span>{tx("Başlangıç")}: <RelativeTime value={restore.startedAt} /></span>
                <span>{tx("Bitiş")}: <RelativeTime value={restore.completedAt} /></span>
                {restore.completedAt && <span>{tx("Süre")}: {formatDuration(restore.startedAt, restore.completedAt)}</span>}
              </span>} />
            </RestoreStatusCard>
            {readyFolder && <Notice tone="info">
              <p>{tx('Dosyalar şu klasörde: {0}', { '0': readyFolder })}</p>
              {agent?.platform?.toLowerCase() === 'linux' && <>
                <code className="mt-2 block break-all rounded-md bg-background px-3 py-2 font-mono text-xs text-foreground">{`sudo cp -r --preserve=timestamps "${readyFolder}/." "<target>"`}</code>
                <p className="mt-2 text-sm text-muted-foreground">{tx('Kopyalanan dosyaların sahibi root olur; gerekirse sahibini değiştirin.')}</p>
              </>}
            </Notice>}
            {otherWarnings.map((warning) => <Notice key={warning.code} tone="warning">{restoreWarningText(warning) ?? tx('Geri yükleme sırasında uyarılar bildirildi; ayrıntıları doğrulama sonucunda ve teknik ayrıntılarda bulabilirsiniz.')}</Notice>)}
          </>}
          {tab === 'details' && <Section title={tx("Seçenekler")}><Facts>
            <Fact label={tx("Dosya bütünlüğü kontrolü istendi")}>{yesNo(restore.options.verifyChecksum)}</Fact>
            <Fact label={tx("Yedek doğrulaması istendi")}>{yesNo(restore.options.verifyBackup)}</Fact>
            {fileRestore ? <>
              <Fact label={tx('Hedef göreli klasör')}>{fileRestore.relativeDirectory || '.'}</Fact>
              <Fact label={tx('Geri yükleme kapsamı')}>{fileRestore.paths?.join(', ') ?? tx('Tüm dosya ve klasörler')}</Fact>
            </> : <Fact label={tx("Aktif bağlantıları sonlandır")}>{yesNo(restore.options.terminateActiveConnections)}</Fact>}
          </Facts></Section>}
          {tab === 'attempts' && <Section title={tx("Denemeler")}>
            {restore.attempts.length === 0 ? <EmptyState message={tx("Henüz deneme yok; yedekleme bilgisayarı görevi alınca deneme bilgileri burada görünür.")} action={<Button onClick={() => void query.refetch()}>{tx("Yenile")}</Button>} /> : <ol className="divide-y divide-border">{restore.attempts.map((attempt) => <li key={attempt.id} className="py-5 first:pt-0 last:pb-0"><article aria-label={tx("{0}. deneme", { "0": attempt.number })} className="space-y-2">
              <div className="flex flex-wrap items-center justify-between gap-2"><h3 className="font-medium">{tx("{0}. deneme", { "0": attempt.number })}</h3><StatusBadge status={attempt.status} /></div>
              <Facts columns={3}>
                <Fact label={tx('Oluşturulma')}><RelativeTime value={attempt.createdAt} /></Fact>
                <Fact label={tx('Yedekleme bilgisayarı aldı')}><RelativeTime value={attempt.leasedAt} /></Fact>
                <Fact label={tx('Başlangıç')}><RelativeTime value={attempt.startedAt} /></Fact>
                <Fact label={tx('Bitiş')}><RelativeTime value={attempt.completedAt} /></Fact>
                <Fact label={fileRestore ? tx('Hedef dosyaların durumu') : tx('Hedef veritabanının durumu')}>{targetStateLabel(attempt.targetState, Boolean(fileRestore))}</Fact>
              </Facts>
              <RestoreProgress stage={attempt.progressStage} percent={attempt.progressPercent} at={attempt.progressAt} status={attempt.status} label={tx("{0}. deneme ilerlemesi", { "0": attempt.number })} />
              {attempt.failureCode && <ErrorNotice failureCode={attempt.failureCode} scope="restore" control={restore.purpose === 'Execution' ? failureControl(attempt.failureCode) : undefined} />}
            </article></li>)}</ol>}
          </Section>}
          {tab === 'parts' && <RestorePartsTable parts={partRows} backupDate={restore.result?.sourceBackup?.backupFinishedAt} />}
          {tab === 'checks' && <Section title={tx("Doğrulama sonucu")}>
            {restore.result ? <div className="space-y-4">
              <Facts><Fact label={tx("Dosya bütünlüğü doğrulandı")}>{yesNo(restore.result.checksumVerified)}</Fact><Fact label={tx("Yedek doğrulandı")}>{yesNo(restore.result.backupVerified)}</Fact></Facts>
              <ul className="divide-y divide-border text-sm">{dedupeChecks(restore.result.preCheck ?? []).map((check, index) => <li key={`${check.checkId}:${index}`} className="flex flex-wrap justify-between gap-2 py-3"><span className="min-w-0 break-words">{precheckLabel(check.checkId)}</span><span className="font-medium">{checkResultLabel(check.status)}</span></li>)}</ul>
            </div> : <EmptyState message={tx("Doğrulama sonucu henüz bildirilmedi; yedekleme bilgisayarı sonucu gönderince kontrol ayrıntıları burada görünür.")} action={<Button onClick={() => void query.refetch()}>{tx("Yenile")}</Button>} />}
          </Section>}
        </div>
        <TechnicalDetails items={technicalItems(restore)} />
      </>}
    </QueryState>
    <ConfirmDialog destructive open={confirmOpen && mayCancel} onClose={() => setConfirmOpen(false)} title={tx("Geri yükleme iptal edilsin mi?")}
      consequence={{
        what: fileRestore
          ? tx('Başarısız veya iptal edilmiş işlemden sonra hedef dosyaları ve varsa korunan geri dönüş verilerini kontrol etmeniz gerekebilir.')
          : tx("İptal isteği yedekleme bilgisayarına iletilir; veritabanı motoru işlemi anında durdurmayabilir. Başlamış bir geri yükleme hedef veritabanını kısmen geri yüklenmiş veya bilinmeyen durumda bırakabilir."),
        who: fileRestore
          ? tx("Hedef klasördeki dosyalar etkilenir. İptal, dosyaların tutarlı durumda olduğunu garanti etmez.")
          : tx("Hedef veritabanı etkilenir. İptal, veritabanının sağlıklı olduğunu garanti etmez."),
        reversible: tx("Hayır. Elle müdahale gerekebilir; geri yüklemeyi yeniden başlatabilirsiniz."),
      }}
      confirmLabel={tx("İptali onayla")} pending={cancel.isPending} error={cancel.error} errorScope="restore" onConfirm={() => void confirmCancel()} />
  </div>
}
