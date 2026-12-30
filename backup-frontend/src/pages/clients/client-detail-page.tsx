import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { useParams } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { QueryState } from '@/components/data/query-state'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { Notice } from '@/components/ui/notice'
import type { Agent } from '@/features/agents/types'
import { PageHeader } from '@/components/ui/page-header'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { buttonVariants } from '@/components/ui/button-variants'
import { Tabs } from '@/components/ui/tabs'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAgent, agentQueryKeys } from '@/features/agents/hooks'
import { revokeAgent } from '@/features/agents/api'
import { AgentTechnicalDetails } from '@/features/agents/agent-technical-details'
import { AgentLogs } from '@/features/agent-logs/agent-logs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { backupJobQueryKeys } from '@/features/backup-jobs/hooks'
import { formatDateTime } from '@/lib/format'
import { supportsDiscovery } from '@/features/discovery/status'
import { useUrlParams, oneOf } from '@/features/lists/url-params'
import { AgentDatabases } from './agent-databases'
import { BandwidthLimitRow } from '@/features/upload-bandwidth/bandwidth-limit-section'
import { useBandwidthTechnicalItems } from '@/features/upload-bandwidth/hooks'
import { AgentDisks } from './agent-disks'
import { BackupJobList } from '@/features/backup-jobs/backup-job-list'
import { AgentSources } from './agent-sources'

const tabs = [
  { value: 'overview', get label() { return tx('Özet') } },
  { value: 'databases', get label() { return tx('Veritabanları') } },
  { value: 'jobs', get label() { return tx('Yedekleme işleri') } },
  { value: 'sources', get label() { return tx('Kaynaklar') } },
  { value: 'disks', get label() { return tx('Diskler') } },
  { value: 'activity', get label() { return tx('Etkinlik') } },
] as const
type TabValue = (typeof tabs)[number]['value']
const tabValues = tabs.map(tab => tab.value)

export function ClientDetailPage() {
  useLanguage()
  const { tenantId } = useTenant()
  const { id = '' } = useParams()
  return <AgentDetailContent key={`${tenantId}:${id}`} tenantId={tenantId} id={id} />
}

function AgentDetailContent({ tenantId, id }: { tenantId: string; id: string }) {
  useLanguage()
  const query = useAgent(tenantId, id)
  const agent = query.data
  const { get, update } = useUrlParams()
  const tab: TabValue = oneOf(get('tab'), tabValues) ?? 'overview'
  const crumbs = [{ label: tx('Yedekleme bilgisayarları'), to: `/tenants/${tenantId}/agents` }, { label: agent?.hostName ?? tx('Adsız bilgisayar') }]
  const large = useLargeScreen()
  const client = useQueryClient()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const revoke = useMutation({ mutationFn: () => revokeAgent(tenantId, id), onSuccess: async () => {
    setConfirmOpen(false)
    await Promise.all([
      client.invalidateQueries({ queryKey: agentQueryKeys.all(tenantId) }),
      client.invalidateQueries({ queryKey: backupJobQueryKeys.all(tenantId) }),
      client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
    ])
  } })
  const revocable = large && agent && agent.status !== 'Revoked'
  if (!id) return <>
    <PageHeader title={tx('Yedekleme bilgisayarı bulunamadı')} crumbs={crumbs} />
    <Notice tone="warning" title={tx('Kayıt bulunamadı')}>{tx('Bu kayıt silinmiş olabilir ya da adres yanlış.')}</Notice>
  </>
  const header = agent
    ? <PageHeader crumbs={crumbs} title={agent.hostName ?? tx('Adsız bilgisayar')}
        description={<>{tx('Son görülme')}: {agent.lastSeenAt ? agent.status === 'Revoked' ? formatDateTime(agent.lastSeenAt) : <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı')}</>}
        meta={agent.status === 'Revoked' ? <StatusBadge domain="agent" status="Revoked" /> : <><StatusBadge domain="agent" status={agent.connectivity} />{agent.status !== 'Active' && <StatusBadge domain="agent" status={agent.status} />}</>}
        actions={revocable && <DropdownMenu><DropdownMenuTrigger className={buttonVariants({ variant: 'outline' })}>{tx('Diğer')}</DropdownMenuTrigger><DropdownMenuContent><DropdownMenuItem variant="destructive" onClick={() => { revoke.reset(); setConfirmOpen(true) }}>{tx('Bilgisayar kaydını iptal et…')}</DropdownMenuItem></DropdownMenuContent></DropdownMenu>}
        tabs={<Tabs label={tx('Bilgisayar bölümleri')} idPrefix="agent" value={tab} items={tabs} onChange={value => update({ tab: value })} />} />
    : <PageHeader crumbs={crumbs.slice(0, 1)} title={tx('Yedekleme bilgisayarı')} />
  return <div className="space-y-6">
    {header}
    <QueryState isPending={query.isPending} error={query.error} notFound={{ backTo: `/tenants/${tenantId}/agents`, backLabel: tx('Yedekleme bilgisayarları') }}>
      {agent && <div role="tabpanel" id={`agent-panel-${tab}`} aria-labelledby={`agent-tab-${tab}`} className="space-y-6">
        {tab === 'overview' && <AgentOverview agent={agent} />}
        {tab === 'databases' && (agent.status === 'Revoked'
          ? <Notice tone="info">{tx('Bilgisayar iptal edildiği için veritabanı listesi gösterilmiyor.')}</Notice>
          : <AgentDatabases agentId={id} supported={supportsDiscovery(agent.capabilities)} />)}
        {tab === 'jobs' && <BackupJobList agentId={id} />}
        {tab === 'sources' && <AgentSources agentId={id} />}
        {tab === 'disks' && <AgentDisks agentId={id} isWindows={agent.platform === 'Windows'} />}
        {tab === 'activity' && <AgentLogs tenantId={tenantId} agentId={id} />}
      </div>}
    </QueryState>
    <ConfirmDialog open={confirmOpen} onClose={() => setConfirmOpen(false)} title={tx('Bilgisayar kaydı iptal edilsin mi?')}
      consequence={{
        what: tx('Bu yedekleme bilgisayarı artık bu çalışma alanına bağlanamaz.'),
        who: tx('Bu bilgisayarda çalışan yedekleme işleri durur.'),
        reversible: tx('Hayır. Yeniden kayıt için yeni bir kimlik gerekir.'),
      }}
      confirmLabel={tx('İptali onayla')} destructive pending={revoke.isPending} error={revoke.error} onConfirm={() => { revoke.mutate() }} />
  </div>
}

function AgentOverview({ agent }: { agent: Agent }) {
  useLanguage()
  const rateDetails = useBandwidthTechnicalItems({ scope: 'agent', id: agent.agentId })
  return <>
    {agent.status === 'Active' && agent.connectivity === 'offline' && <Notice tone="warning">{tx('Bu bilgisayar çevrimdışı; yedeklemeler bilgisayar yeniden bağlanana kadar çalışmaz. Bilgisayarın açık olduğunu ve yedekleme programının çalıştığını kontrol edin.')}</Notice>}
    <Section title={tx('Bilgisayar bilgileri')}>
      <SettingRows>
        <SettingRow name={tx('Platform')} value={agent.platform ?? '-'} />
        <SettingRow name={tx('Yedekleme programı sürümü')} value={agent.agentVersion ?? '-'} />
        <SettingRow name={tx('İşletim sistemi')} value={agent.osDescription ?? '-'} />
        <SettingRow name={tx('Eklenme')} value={agent.enrolledAt ? <RelativeTime value={agent.enrolledAt} /> : '-'} />
        <BandwidthLimitRow target={{ scope: 'agent', id: agent.agentId }} name={agent.hostName ?? tx('Adsız bilgisayar')} />
      </SettingRows>
    </Section>
    <AgentTechnicalDetails agent={agent} extra={rateDetails} />
  </>
}
