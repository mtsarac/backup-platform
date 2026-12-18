import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import { Select } from '@/components/ui/text-input'
import { useState } from 'react'
import { Loader2 } from 'lucide-react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { StatusBadge } from '@/components/ui/status-badge'
import type { Agent } from '@/features/agents/types'
import { DatabaseTable } from '@/features/discovery/database-table'
import { useAutoRescan, useDiscoveryAgents, useDiscoveryInstance, useDiscoveryInstances } from '@/features/discovery/hooks'
import { selectableNames } from '@/features/discovery/job-prefill'
import { canCreateJob, engineLabels, instanceEndpoint, instanceUnusableReason, isRescanThrottled, plainReasonText, supportsDiscovery } from '@/features/discovery/status'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { discoveredDatabasesPath } from '@/lib/routes'
import { failureMessage } from '@/lib/api/failure-messages'
import { useTenant } from '@/features/tenancy/use-tenant'
import { DiscoveryCredentialDialog } from './discovery-credential-dialog'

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
  const [credentialFor, setCredentialFor] = useState('')
  const [shownAgent, setShownAgent] = useState(startAgent)
  if (startAgent !== shownAgent) {
    setShownAgent(startAgent)
    setPickedAgent(startAgent)
    setPickedInstance('')
    setPicked([])
    setCredentialFor('')
  }
  const supported = agents.filter(agent => supportsDiscovery(agent.capabilities))
  const agentId = supported.some(agent => agent.agentId === pickedAgent) ? pickedAgent : supported.length === 1 ? supported[0]!.agentId : ''
  const statuses = useDiscoveryAgents(Boolean(agentId), agentId)
  const { rescan } = useAutoRescan(agentId, Boolean(agentId), statuses.data?.items)
  const instances = useDiscoveryInstances({ agentId }, Boolean(agentId))
  const discovered = (instances.data?.items ?? []).filter(item => item.agentId === agentId && item.presence === 'Present')
  const unusable = discovered.filter(item => !canCreateJob(item))
  const instanceId = discovered.some(item => item.id === pickedInstance) ? pickedInstance : ''
  const detail = useDiscoveryInstance(instanceId)
  const instance = detail.data
  const names = instance ? selectableNames(instance, picked) : []
  const status = statuses.data?.items.find(item => item.agentId === agentId)
  const scanning = agentId ? statuses.scanningFor(agentId) : statuses.scanning
  if (supported.length === 0) return <Notice tone="info">{tx("Otomatik keşfi destekleyen bilgisayar yok. Kaynağı elle yapılandırın.")}</Notice>
  return <div className="space-y-3">
    {supported.length === 1 && <p className="text-sm text-foreground"><span className="font-medium text-foreground">{tx("Yedekleme bilgisayarı")}:</span> {supported[0]!.hostName ?? tx('Adsız bilgisayar')}</p>}
    {supported.length > 1 && <Field id="discovery-agent" label={tx("Keşif Agent'ı")}>{control => <Select {...control} value={agentId} onChange={event => { setPickedAgent(event.target.value); setPickedInstance(''); setPicked([]); setCredentialFor('') }}>
      <option value="">{tx("Agent seçin")}</option>{supported.map(agent => <option key={agent.agentId} value={agent.agentId}>{agent.hostName ?? tx('Adsız Agent')}</option>)}</Select>}</Field>}
    {agentId && <>
      {statuses.error ? <ErrorNotice error={statuses.error} onRetry={() => void statuses.refetch()} />
        : scanning ? <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><Loader2 aria-hidden="true" className="size-4 animate-spin text-primary" />{tx("Veritabanları aranıyor…")}</p>
        : status?.lastOutcome === 'Failed' ? <div className="space-y-2" role="status" aria-label={tx("Tarama durumu")}>
          <StatusBadge level="urgent">{tx("Tarama başarısız")}</StatusBadge>
          <p className="text-sm text-muted-foreground">{plainReasonText(status.lastFailureCode) ?? tx('Bilgisayara ulaşılamadı ya da tarama tamamlanamadı. Yeniden tarayın.')}</p>
          <Button type="button" variant="outline" size="sm" disabled={rescan.isPending} onClick={() => rescan.mutate(agentId)}>{tx("Yeniden tara")}</Button>
        </div> : null}
      {rescan.error && (isRescanThrottled(rescan.error) ? <Notice>{failureMessage('rescan_too_soon')}</Notice> : <ErrorNotice error={rescan.error} onRetry={() => rescan.mutate(agentId)} />)}
    </>}
    {agentId && <QueryState isPending={instances.isPending} error={instances.error}>
      {discovered.length === 0 ? <Notice tone="info">{tx("Bu bilgisayarda kullanılabilir veritabanı sunucusu yok.")}{' '}<Link className={linkClass} to={discoveredDatabasesPath(tenantId)}>{tx("Bulunan veritabanları sayfasına gidin")}</Link></Notice>
        : <Field id="discovery-instance" label={tx("Instance")}>{control => <Select {...control} value={instanceId} onChange={event => {
          const id = event.target.value
          setPickedInstance(id)
          setPicked([])
          const chosen = discovered.find(item => item.id === id)
          setCredentialFor(chosen && chosen.access !== 'Authenticated' ? id : '')
        }}>
          <option value="">{tx("Instance seçin")}</option>{discovered.map(item => <option key={item.id} value={item.id}>{item.displayName} · {engineLabels[item.engine]} · {instanceEndpoint(item)}{canCreateJob(item) ? '' : ' · ' + (instanceUnusableReason(item) ?? '')}</option>)}</Select>}</Field>}
      {unusable.length > 0 ? <Notice tone="info">{unusable.map(item => item.displayName + ': ' + (instanceUnusableReason(item) ?? '')).join(' · ')}{' '}<Link className={linkClass} to={discoveredDatabasesPath(tenantId)}>{tx("Bulunan veritabanları sayfasına gidin")}</Link></Notice> : null}
    </QueryState>}
    {instanceId && <QueryState isPending={detail.isPending} error={detail.error}>
      {instance && <>
        {instance.access !== 'Authenticated' && <Notice tone="warning">{tx("Veritabanlarını listelemek için giriş bilgilerini girin.")}{' '}<Button type="button" variant="outline" size="sm" onClick={() => setCredentialFor(instance.id)}>{tx("Giriş bilgilerini gir")}</Button></Notice>}
        <DatabaseTable instance={instance} selected={picked} onChange={setPicked} onCredentialsNeeded={name => { setPicked(current => current.includes(name) ? current : [...current, name]); setCredentialFor(instance.id) }} />
        <Button type="button" disabled={names.length === 0} onClick={() => onApply(instance, names)}>{tx("Seçimi uygula")}{names.length > 0 ? ` (${names.length})` : ''}</Button>
        {credentialFor === instance.id && <DiscoveryCredentialDialog key={instance.id} instance={instance} onClose={() => setCredentialFor('')} />}
      </>}
    </QueryState>}
  </div>
}
