import { tx, useLanguage } from '@/lib/i18n'
import { Building2, CalendarClock, ChevronRight, Monitor, Users } from 'lucide-react'
import { Link } from 'react-router-dom'
import { KpiCard } from '@/components/data/kpi-card'
import { formatDateTime } from '@/lib/format'
import { PageHeader } from '@/components/ui/page-header'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { usePlatformEncryptionStatus, usePlatformSummary, useSystemStatus } from '@/features/platform/hooks'
import { platformPaths } from '@/features/platform/paths'
import { attentionItems, highestLevel } from '@/features/platform/status/attention'
import { CertificatesSection } from '@/features/platform/status/certificates-section'
import { DashboardStorageTable } from '@/features/platform/storage/dashboard-storage-table'
import type { PlatformSummary, SystemStatus } from '@/features/platform/types'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { Card } from '@/components/ui/card'
import { StatusBadge } from '@/components/ui/status-badge'
import { Tabs } from '@/components/ui/tabs'
import { useUrlParams } from '@/features/lists/url-params'
import { WorkspacesTable } from '@/features/platform/workspaces-table'

const statusLineClass = 'flex flex-wrap items-center gap-x-3 gap-y-1 text-base font-semibold text-foreground'

const tabs = [
  { value: 'summary', get label() { return tx("Özet") } },
  { value: 'capacity', get label() { return tx("Kapasite") } },
  { value: 'unassigned', get label() { return tx("Plansız çalışma alanları") } },
  { value: 'certificates', get label() { return tx('Sertifikalar') } },
] as const

export function PlatformDashboardPage() {
  useLanguage()
  const { get, update } = useUrlParams()
  const tab = tabs.find((item) => item.value === get('tab'))?.value ?? 'summary'
  return <div className="space-y-6">
    <PageHeader title={tx("Platform özeti")} description={tx("Tüm çalışma alanlarının genel durumu.")} />
    <div>
      <Tabs label={tx("Platform özeti bölümleri")} idPrefix="overview" value={tab} items={tabs} onChange={(value) => update({ tab: value })} />
      <div role="tabpanel" id={`overview-panel-${tab}`} aria-labelledby={`overview-tab-${tab}`} className="space-y-6">
        {tab === 'summary' && <DashboardSummary />}
        {tab === 'capacity' && <><DashboardStorageTable attention /><DashboardStorageTable /></>}
        {tab === 'unassigned' && <WorkspacesTable unassigned assignable paramPrefix="unassigned-" caption={tx("Plan atanmamış çalışma alanları")}
          searchLabel={tx('Çalışma alanı ara')} emptyMessage={tx('Plan atanmamış çalışma alanı yok.')} />}
        {tab === 'certificates' && <CertificatesSection />}
      </div>
    </div>
  </div>
}

function DashboardSummary() {
  useLanguage()
  const query = usePlatformSummary()
  const status = useSystemStatus()
  const data = query.data
  const encryption = usePlatformEncryptionStatus().data
  return <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
    {data && <>
      {encryption && (encryption.platformRecovery.state === 'configured'
        ? <p className={statusLineClass}>
            <StatusBadge level="safe">{tx("Platform kurtarma anahtarı hazır")}</StatusBadge>
            {encryption.platformRecovery.keyId && <span>{tx("Platform kurtarma anahtarı kimliği")}: <code className="font-mono">{encryption.platformRecovery.keyId}</code></span>}
          </p>
        : encryption.platformRecovery.state === 'unavailable'
          ? <Notice tone="warning">{tx('Platform kurtarma anahtarı okunamıyor; yeni şifreli yedekler reddedilir.')}</Notice>
          : <Notice tone="warning">{tx("Platform kurtarma anahtarı yapılandırılmamış: yeni şifreli yedekler yalnızca uygulamanın anahtarıyla açılabilir. Uygulamanın anahtarı kaybolursa bu dosyalar açılamayabilir.")}</Notice>)}
      <DashboardAttention data={data} status={status.data} isPending={status.isPending} error={status.error} onRetry={() => void status.refetch()} />
      <Card padding="none" className="grid grid-cols-2 xl:grid-cols-4 xl:divide-x xl:divide-border">
        <KpiCard bare icon={Building2} to={platformPaths.tenants} label={tx("Çalışma alanları")} value={data.tenants} />
        <KpiCard bare icon={Users} to={platformPaths.users} label={tx("Kullanıcılar")} value={data.users} />
        <KpiCard bare icon={Monitor} to={platformPaths.agents()} label={tx("Yedekleme bilgisayarları")} value={data.agents.total} hint={tx("{0} çevrimiçi · {1} iptal edilmiş", { "0": data.agents.online, "1": data.agents.revoked })} />
        <KpiCard bare icon={CalendarClock} label={tx("Etkin yedekleme işleri")} value={data.enabledBackupJobs} />
      </Card>
    </>}
  </QueryState>
}

function DashboardAttention({ data, status, isPending, error, onRetry }: { data: PlatformSummary; status?: SystemStatus | null; isPending: boolean; error: unknown; onRetry: () => void }) {
  useLanguage()
  const items = attentionItems(data, status)
  const failed = Boolean(error)
  const calm = Boolean(status) && !failed && items.length === 0
  return <section className="space-y-3">
    {isPending && !status && !failed
      ? <div className="h-6 w-56 animate-pulse rounded bg-muted" aria-hidden="true" />
      : <div role="status" className={statusLineClass}>
        <StatusBadge level={highestLevel(items, failed ? 'attention' : 'safe')} />
        <h2>{failed ? tx('Sistem durumu alınamadı') : items.length > 0 ? tx("{0} konu ilgi bekliyor", { "0": items.length }) : tx('Her şey yolunda')}</h2>
        {calm && <span className="text-sm font-normal text-muted-foreground">{tx('Kontrol saati: {0}', { '0': formatDateTime(status!.generatedAt) })}</span>}
      </div>}
    {failed && <ErrorNotice error={error} onRetry={onRetry} />}
    {items.length > 0 && <Card as="ul" padding="none" aria-label={tx("Dikkat gerektirenler")} className="divide-y divide-border">
      {items.map((item) => <li key={item.key}>
        <Link className="flex min-h-control items-center justify-between gap-3 px-4 py-2.5 text-body text-primary hover:bg-muted" to={item.to}>
          <span className="flex min-w-0 flex-wrap items-center gap-2">
            <StatusBadge level={item.level} />
            <span className="min-w-0 break-words">{item.text}</span>
          </span>
          <ChevronRight aria-hidden="true" className="size-4 shrink-0" />
        </Link>
      </li>)}
    </Card>}
  </section>
}
