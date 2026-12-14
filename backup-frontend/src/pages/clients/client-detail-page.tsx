import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { useParams } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { QueryState } from '@/components/data/query-state'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { Notice } from '@/components/ui/notice'
import type { Agent } from '@/features/agents/types'
import { PageHeader } from '@/components/ui/page-header'
import { Fact, Facts, Section } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useAgent, agentQueryKeys } from '@/features/agents/hooks'
import { revokeAgent } from '@/features/agents/api'
import { AgentTechnicalDetails } from '@/features/agents/agent-technical-details'
import { AgentLogs } from '@/features/agent-logs/agent-logs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { backupJobQueryKeys } from '@/features/backup-jobs/hooks'
import { LimitDialog } from '@/features/upload-bandwidth/limit-dialog'
import { useUploadBandwidth } from '@/features/upload-bandwidth/hooks'
import { formatBandwidth } from '@/features/upload-bandwidth/units'
import { formatDateTime } from '@/lib/format'
import { supportsDiscovery } from '@/features/discovery/status'
import { useUrlParams, oneOf } from '@/features/lists/url-params'
import { AgentDatabases } from './agent-databases'
import { BandwidthLimitSection } from '@/features/upload-bandwidth/bandwidth-limit-section'
import { AgentDisks } from './agent-disks'
import { AgentJobs } from './agent-jobs'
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
  if (!id) return <>
    <PageHeader title={tx('Yedekleme bilgisayarı bulunamadı')} crumbs={crumbs} />
    <Notice tone="warning" title={tx('Kayıt bulunamadı')}>{tx('Bu kayıt silinmiş olabilir ya da adres yanlış.')}</Notice>
  </>
  const header = agent
    ? <PageHeader crumbs={crumbs} title={agent.hostName ?? tx('Adsız bilgisayar')}
        description={<>{tx('Son görülme')}: {agent.lastSeenAt ? agent.status === 'Revoked' ? formatDateTime(agent.lastSeenAt) : <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı')}</>}
        meta={agent.status === 'Revoked' ? <StatusBadge domain="agent" status="Revoked" /> : <><StatusBadge domain="agent" status={agent.connectivity} />{agent.status !== 'Active' && <StatusBadge domain="agent" status={agent.status} />}</>}
        tabs={<Tabs label={tx('Bilgisayar bölümleri')} idPrefix="agent" value={tab} items={tabs} onChange={value => update({ tab: value })} />} />
    : <PageHeader crumbs={crumbs.slice(0, 1)} title={tx('Yedekleme bilgisayarı')} />
  return <div className="space-y-6">
    {header}
    <QueryState isPending={query.isPending} error={query.error} notFound={{ backTo: `/tenants/${tenantId}/agents`, backLabel: tx('Yedekleme bilgisayarları') }}>
      {agent && <div role="tabpanel" id={`agent-panel-${tab}`} aria-labelledby={`agent-tab-${tab}`} className="space-y-6">
        {tab === 'overview' && <AgentOverview agent={agent} tenantId={tenantId} />}
        {tab === 'databases' && (agent.status === 'Revoked'
          ? <Notice tone="info">{tx('Bilgisayar iptal edildiği için veritabanı listesi gösterilmiyor.')}</Notice>
          : <AgentDatabases agentId={id} supported={supportsDiscovery(agent.capabilities)} />)}
        {tab === 'jobs' && <AgentJobs agentId={id} />}
        {tab === 'sources' && <AgentSources agentId={id} />}
        {tab === 'disks' && <AgentDisks agentId={id} isWindows={agent.platform === 'Windows'} />}
        {tab === 'activity' && <AgentLogs tenantId={tenantId} agentId={id} />}
      </div>}
    </QueryState>
  </div>
}

function AgentOverview({ agent, tenantId }: { agent: Agent; tenantId: string }) {
  useLanguage()
  const large = useLargeScreen()
  const client = useQueryClient()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const revoke = useMutation({ mutationFn: () => revokeAgent(tenantId, agent.agentId), onSuccess: async () => {
    setConfirmOpen(false)
    await Promise.all([
      client.invalidateQueries({ queryKey: agentQueryKeys.all(tenantId) }),
      client.invalidateQueries({ queryKey: backupJobQueryKeys.all(tenantId) }),
      client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
    ])
  } })
  return <>
    {agent.status === 'Active' && agent.connectivity === 'offline' && <Notice tone="warning">{tx('Bu bilgisayar çevrimdışı; yedeklemeler bilgisayar yeniden bağlanana kadar çalışmaz. Bilgisayarın açık olduğunu ve yedekleme programının çalıştığını kontrol edin.')}</Notice>}
    <Section title={tx('Bilgisayar bilgileri')} className="rounded-lg border border-border p-4">
      <Facts columns={3}>
        <Fact label={tx('Platform')}>{agent.platform ?? '-'}</Fact>
        <Fact label={tx('Yedekleme programı sürümü')}>{agent.agentVersion ?? '-'}</Fact>
        <Fact label={tx('İşletim sistemi')}>{agent.osDescription ?? '-'}</Fact>
        <Fact label={tx('Son görülme')}>{agent.lastSeenAt ? <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı')}</Fact>
        <Fact label={tx('Eklenme')}>{agent.enrolledAt ? <RelativeTime value={agent.enrolledAt} /> : '-'}</Fact>
      </Facts>
    </Section>
    <BandwidthLimitSection target={{ scope: 'agent', id: agent.agentId }} name={agent.hostName ?? tx('Adsız bilgisayar')} />
    {large && agent.status !== 'Revoked' && <Section title={tx('Bilgisayar kaydı')} tone="danger"
      description={tx('Bu bilgisayar artık bu çalışma alanına bağlanamaz ve üzerindeki yedekleme işleri durur.')}
      actions={<Button variant="destructive" onClick={() => { revoke.reset(); setConfirmOpen(true) }}>{tx('Bilgisayar kaydını iptal et')}</Button>}>
      <ConfirmDialog open={confirmOpen} onClose={() => setConfirmOpen(false)} title={tx('Bilgisayar kaydı iptal edilsin mi?')}
        consequence={{
          what: tx('Bu yedekleme bilgisayarı artık bu çalışma alanına bağlanamaz.'),
          who: tx('Bu bilgisayarda çalışan yedekleme işleri durur.'),
          reversible: tx('Hayır. Yeniden kayıt için yeni bir kimlik gerekir.'),
        }}
        confirmLabel={tx('İptali onayla')} destructive pending={revoke.isPending} error={revoke.error} onConfirm={() => { revoke.mutate() }} />
    </Section>}
    <AgentTechnicalDetails agent={agent} />
  </>
}

function BandwidthSection({ agentId, name }: { agentId: string; name: string }) {
  useLanguage()
  const large = useLargeScreen()
  const data = useUploadBandwidth()
  const [editing, setEditing] = useState(false)
  const current = data.data?.agents.find(item => item.agentId === agentId)?.bytesPerSecond ?? null
  return <Section title={tx('Yükleme hız sınırı')} description={tx('Bu bilgisayardan yapılan yüklemeler için üst sınır.')} className="rounded-lg border border-border p-4"
    actions={large && data.data ? <Button variant="outline" onClick={() => setEditing(true)}>{tx('Sınırı değiştir')}</Button> : undefined}>
    <p className="text-sm text-foreground">{data.isPending ? tx('Yükleniyor…') : current === null ? tx('Sınırsız') : formatBandwidth(current)}</p>
    {editing && data.data && <LimitDialog target={{ scope: 'agent', id: agentId }} name={name} current={current} minimum={data.data.minimumBytesPerSecond} maximum={data.data.maximumBytesPerSecond} onClose={() => setEditing(false)} />}
  </Section>
}
