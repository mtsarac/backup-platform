import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import { Select } from '@/components/ui/text-input'
import { useState } from 'react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { linkClass } from '@/components/ui/form-styles'
import { Notice } from '@/components/ui/notice'
import type { Agent } from '@/features/agents/types'
import { DatabaseTable } from '@/features/discovery/database-table'
import { useDiscoveryInstance, useDiscoveryInstances } from '@/features/discovery/hooks'
import { selectableNames } from '@/features/discovery/job-prefill'
import { canCreateJob, engineLabels, instanceEndpoint, instanceUnusableReason, supportsDiscovery } from '@/features/discovery/status'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { discoveredDatabasesPath } from '@/lib/routes'
import { useTenant } from '@/features/tenancy/use-tenant'

export interface DiscoverySourceProps {
  agents: readonly Agent[]
  agentId: string
  instanceId?: string
  onApply: (instance: DiscoveryInstanceDetail, databases: string[]) => void
}

export function DiscoverySourcePicker({ agents, agentId: startAgent, instanceId: startInstance = '', onApply }: DiscoverySourceProps) {
  useLanguage()
  const { tenantId } = useTenant()
  const [pickedAgent, setPickedAgent] = useState(startAgent)
  const [pickedInstance, setPickedInstance] = useState(startInstance)
  const [picked, setPicked] = useState<string[]>([])
  const supported = agents.filter(agent => supportsDiscovery(agent.capabilities))
  const agentId = supported.some(agent => agent.agentId === pickedAgent) ? pickedAgent : supported.length === 1 ? supported[0]!.agentId : ''
  const instances = useDiscoveryInstances({ agentId }, Boolean(agentId))
  const discovered = (instances.data?.items ?? []).filter(item => item.presence === 'Present')
  const usable = discovered.filter(canCreateJob)
  const unusable = discovered.filter(item => canCreateJob(item) ? false : true)
  const instanceId = usable.some(item => item.id === pickedInstance) ? pickedInstance : ''
  const detail = useDiscoveryInstance(instanceId)
  const instance = detail.data
  const names = instance ? selectableNames(instance, picked) : []
  if (supported.length === 0) return <Notice tone="info">{tx("Otomatik keşfi destekleyen bilgisayar yok. Kaynağı elle yapılandırın.")}</Notice>
  return <div className="space-y-3">
    {supported.length === 1 && <p className="text-sm text-foreground"><span className="font-medium text-foreground">{tx("Yedekleme bilgisayarı")}:</span> {supported[0]!.hostName ?? tx('Adsız bilgisayar')}</p>}
    {supported.length > 1 && <Field id="discovery-agent" label={tx("Keşif Agent'ı")}>{control => <Select {...control} value={agentId} onChange={event => { setPickedAgent(event.target.value); setPickedInstance(''); setPicked([]) }}>
      <option value="">{tx("Agent seçin")}</option>{supported.map(agent => <option key={agent.agentId} value={agent.agentId}>{agent.hostName ?? tx('Adsız Agent')}</option>)}</Select>}</Field>}
    {agentId && <QueryState isPending={instances.isPending} error={instances.error}>
      {discovered.length === 0 ? <Notice tone="info">{tx("Bu bilgisayarda kullanılabilir veritabanı sunucusu yok.")}{' '}<Link className={linkClass} to={discoveredDatabasesPath(tenantId)}>{tx("Bulunan veritabanları sayfasına gidin")}</Link></Notice>
        : <Field id="discovery-instance" label={tx("Instance")}>{control => <Select {...control} value={instanceId} onChange={event => { setPickedInstance(event.target.value); setPicked([]) }}>
          <option value="">{tx("Instance seçin")}</option>{discovered.map(item => <option key={item.id} value={item.id} disabled={!canCreateJob(item)}>{item.displayName} · {engineLabels[item.engine]} · {instanceEndpoint(item)}{canCreateJob(item) ? '' : ' · ' + (instanceUnusableReason(item) ?? '')}</option>)}</Select>}</Field>}
      {unusable.length > 0 ? <Notice tone="info">{unusable.map(item => item.displayName + ': ' + (instanceUnusableReason(item) ?? '')).join(' · ')}{' '}<Link className={linkClass} to={discoveredDatabasesPath(tenantId)}>{tx("Bulunan veritabanları sayfasına gidin")}</Link></Notice> : null}
    </QueryState>}
    {instanceId && <QueryState isPending={detail.isPending} error={detail.error}>
      {instance && <><DatabaseTable instance={instance} selected={picked} onChange={setPicked} />
        <Button type="button" disabled={names.length === 0} onClick={() => onApply(instance, names)}>{tx("Seçimi uygula")}{names.length > 0 ? ` (${names.length})` : ''}</Button></>}
    </QueryState>}
  </div>
}
