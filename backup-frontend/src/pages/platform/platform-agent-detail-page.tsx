import { tx, useLanguage } from '@/lib/i18n'
import { Link, useParams } from 'react-router-dom'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { AgentTechnicalDetails } from '@/features/agents/agent-technical-details'
import { platformCrumb } from '@/features/platform/crumbs'
import { usePlatformAgent } from '@/features/platform/hooks'
import { platformPaths } from '@/features/platform/paths'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

export function PlatformAgentDetailPage() {
  useLanguage()
  const { tenantId = '', agentId = '' } = useParams()
  const query = usePlatformAgent(tenantId, agentId)
  const agent = query.data
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb, { label: tx('Yedekleme bilgisayarları'), to: platformPaths.agents() }, { label: agent ? agent.hostName ?? tx('Adsız bilgisayar') : tx('Yedekleme bilgisayarı') }]} title={agent ? agent.hostName ?? tx('Adsız bilgisayar') : tx('Yedekleme bilgisayarı')}
      description={agent && <>{tx("Çalışma alanı:")}{' '}<Link className={linkClass} to={platformPaths.tenant(agent.tenantId)}>{agent.tenantName}</Link>{' · '}<span>{tx("Son görülme")}{': '}{agent.lastSeenAt ? <RelativeTime value={agent.lastSeenAt} /> : tx('Henüz bağlanmadı')}</span></>}
      meta={agent && <><StatusBadge domain="agent" status={agent.connectivity} />{agent.status !== 'Active' && <StatusBadge domain="agent" status={agent.status} />}</>} />
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error} notFound={{ backTo: platformPaths.agents(), backLabel: tx('Yedekleme bilgisayarları') }}>
      {agent && <Section card><AgentTechnicalDetails agent={agent} /></Section>}
    </QueryState>
  </div>
}
