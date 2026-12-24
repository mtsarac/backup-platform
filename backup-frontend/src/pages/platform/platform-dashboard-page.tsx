import { tx, useLanguage } from '@/lib/i18n'
import { AlertTriangle, Building2, CalendarClock, ChevronRight, Monitor, Users } from 'lucide-react'
import { Link } from 'react-router-dom'
import { KpiCard } from '@/components/data/kpi-card'
import { StatusBadge } from '@/components/ui/status-badge'
import { PageHeader } from '@/components/ui/page-header'
import { Notice } from '@/components/ui/notice'
import { usePlatformEncryptionStatus, usePlatformSummary } from '@/features/platform/hooks'
import { platformPaths } from '@/features/platform/paths'
import { DashboardQuotaAttention } from '@/features/platform/storage/dashboard-quota-attention'
import { DashboardStorage } from '@/features/platform/storage/dashboard-storage'
import type { PlatformSummary } from '@/features/platform/types'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { Card } from '@/components/ui/card'
import { Tabs } from '@/components/ui/tabs'
import { useUrlParams } from '@/features/lists/url-params'
import { WorkspacesTable } from '@/features/platform/workspaces-table'

const statusLineClass = 'flex flex-wrap items-center gap-x-3 gap-y-1 text-base font-semibold text-foreground'
interface Attention { key: string; text: string; to: string }

function attentionItems(data: PlatformSummary): Attention[] {
  const items: Attention[] = []
  if (data.failedRunsLast24Hours > 0) items.push({ key: 'runs', text: tx("Son 24 saatte {0} yedekleme denemesi başarısız oldu.", { "0": data.failedRunsLast24Hours }), to: platformPaths.audit() })
  if (data.agents.offline > 0) items.push({ key: 'offline', text: tx("{0} yedekleme bilgisayarı çevrimdışı.", { "0": data.agents.offline }), to: `${platformPaths.agents()}?connectivity=offline` })
  if (data.agents.unknown > 0) items.push({ key: 'unknown', text: tx("{0} yedekleme bilgisayarının bağlantı durumu bilinmiyor.", { "0": data.agents.unknown }), to: `${platformPaths.agents()}?connectivity=unknown` })
  if (data.agents.disabled > 0) items.push({ key: 'disabled', text: tx("{0} yedekleme bilgisayarı devre dışı bırakılmış.", { "0": data.agents.disabled }), to: `${platformPaths.agents()}?status=Disabled` })
  return items
}

const tabs = [
  { value: 'summary', get label() { return tx("Özet") } },
  { value: 'capacity', get label() { return tx("Kapasite") } },
  { value: 'unassigned', get label() { return tx("Plansız çalışma alanları") } },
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
        {tab === 'capacity' && <><DashboardQuotaAttention /><DashboardStorage /></>}
        {tab === 'unassigned' && <WorkspacesTable unassigned assignable paramPrefix="unassigned-" caption={tx("Plan atanmamış çalışma alanları")}
          searchLabel={tx('Çalışma alanı ara')} emptyMessage={tx('Plan atanmamış çalışma alanı yok.')} />}
      </div>
    </div>
  </div>
}

function DashboardSummary() {
  useLanguage()
  const query = usePlatformSummary()
  const data = query.data
  const encryption = usePlatformEncryptionStatus().data
  return <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
    {data && <>
      {encryption && (encryption.platformRecovery.configured
        ? <p className={statusLineClass}>
            <StatusBadge level="safe">{tx("Platform kurtarma anahtarı hazır")}</StatusBadge>
            {encryption.platformRecovery.keyId && <span>{tx("Platform kurtarma anahtarı kimliği")}: <code className="font-mono">{encryption.platformRecovery.keyId}</code></span>}
          </p>
        : <Notice tone="warning">{tx("Platform kurtarma anahtarı yapılandırılmamış: yeni şifreli yedekler yalnızca uygulamanın anahtarıyla açılabilir. Uygulamanın anahtarı kaybolursa bu dosyalar açılamayabilir.")}</Notice>)}
      <DashboardAttention data={data} />
      <Card padding="none" className="grid grid-cols-2 xl:grid-cols-4 xl:divide-x xl:divide-border">
        <KpiCard bare icon={Building2} to={platformPaths.tenants} label={tx("Çalışma alanları")} value={data.tenants} />
        <KpiCard bare icon={Users} to={platformPaths.users} label={tx("Kullanıcılar")} value={data.users} />
        <KpiCard bare icon={Monitor} to={platformPaths.agents()} label={tx("Yedekleme bilgisayarları")} value={data.agents.total} hint={tx("{0} çevrimiçi · {1} iptal edilmiş", { "0": data.agents.online, "1": data.agents.revoked })} />
        <KpiCard bare icon={CalendarClock} label={tx("Etkin yedekleme işleri")} value={data.enabledBackupJobs} />
      </Card>
    </>}
  </QueryState>
}

function DashboardAttention({ data }: { data: PlatformSummary }) {
  useLanguage()
  const items = attentionItems(data)
  return <section>
    <div role="status" className={statusLineClass}>
      <StatusBadge level={items.length > 0 ? 'attention' : 'safe'} />
      <h2>{items.length > 0 ? tx("{0} konu ilgi bekliyor", { "0": items.length }) : tx("Dikkat gerektiren bir durum yok.")}</h2>
    </div>
    {items.length > 0 && <Card as="ul" padding="none" aria-label={tx("Dikkat gerektirenler")} className="mt-4 divide-y divide-border">
      {items.map((item) => <li key={item.key}>
        <Link className="flex min-h-control items-center justify-between gap-3 px-4 py-2.5 text-body text-primary hover:bg-muted" to={item.to}>
          <span className="flex min-w-0 items-center gap-2"><AlertTriangle aria-hidden="true" className="size-4 shrink-0 text-warning" /><span className="min-w-0 break-words">{item.text}</span></span>
          <ChevronRight aria-hidden="true" className="size-4 shrink-0" />
        </Link>
      </li>)}
    </Card>}
  </section>
}
