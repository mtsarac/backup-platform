import { tx, useLanguage } from '@/lib/i18n'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { useRef, useState } from 'react'
import { Loader2 } from 'lucide-react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { StatusBadge } from '@/components/ui/status-badge'
import type { Agent } from '@/features/agents/types'
import { DatabaseTable } from '@/features/discovery/database-table'
import { useAutoRescan, useDiscoveryAgents, useDiscoveryInstance, useDiscoveryInstances } from '@/features/discovery/hooks'
import { selectableNames } from '@/features/discovery/job-prefill'
import { canCreateJob, engineLabels, instanceEndpoint, instanceUnusableReason, isRescanThrottled, plainReasonText, supportsDiscovery } from '@/features/discovery/status'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { actionName } from '@/lib/accessible-name'
import { failureMessage } from '@/lib/api/failure-messages'
import { DiscoveryCredentialDialog } from './discovery-credential-dialog'

export interface DiscoverySourceProps {
  agents: readonly Agent[]
  agentId: string
  instanceId?: string
  onApply: (instance: DiscoveryInstanceDetail, databases: string[]) => void
  onManual: () => void
}

export function DiscoverySourcePicker({ agents, agentId: startAgent, instanceId: startInstance = '', onApply, onManual }: DiscoverySourceProps) {
  useLanguage()
  const focusReturn = useRef<HTMLElement | null>(null)
  const wrapper = useRef<HTMLDivElement>(null)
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
    focusReturn.current = null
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
  const manualButton = <Button type="button" variant="outline" size="sm" onClick={onManual}>{tx("Elle yapılandır")}</Button>
  const manualRow = <div className="flex flex-wrap items-center gap-3">
    {manualButton}
    <p className="min-w-0 flex-1 text-sm text-muted-foreground">{tx("Listede olmayan bir veritabanı için bağlantı bilgilerini kendiniz girersiniz.")}</p>
  </div>
  if (supported.length === 0) return <div className="space-y-4"><Notice tone="info">{tx("Otomatik keşfi destekleyen bilgisayar yok. Kaynağı elle yapılandırın.")}</Notice>{manualRow}</div>
  const empty = Boolean(agentId) && !scanning && !instances.isPending && !instances.error && discovered.length === 0
  return <div ref={wrapper} tabIndex={-1} className="space-y-3 outline-none">
    {supported.length === 1 && <p className="text-sm text-foreground"><span className="font-medium text-foreground">{tx("Yedekleme bilgisayarı")}:</span> {supported[0]!.hostName ?? tx('Adsız bilgisayar')}</p>}
    {supported.length > 1 && <SearchablePicker label={tx("Keşif Agent'ı")} value={agentId} placeholder={tx("Agent seçin")} options={supported.map(agent => ({ value: agent.agentId, label: agent.hostName ?? tx('Adsız Agent') }))}
      onChange={value => { setPickedAgent(value); setPickedInstance(''); setPicked([]); setCredentialFor(''); focusReturn.current = null }} />}
    {agentId && <>
      {statuses.error ? <ErrorNotice error={statuses.error} onRetry={() => void statuses.refetch()} />
        : scanning ? <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><Loader2 aria-hidden="true" className="size-4 animate-spin text-primary" />{tx("Veritabanları aranıyor…")}</p>
        : status?.lastOutcome === 'Failed' ? <div className="space-y-2" role="status" aria-label={tx("Tarama durumu")}>
          <StatusBadge level="urgent">{tx("Tarama başarısız")}</StatusBadge>
          <p className="text-sm text-muted-foreground">{plainReasonText(status.lastFailureCode) ?? tx('Bilgisayara ulaşılamadı ya da tarama tamamlanamadı. Yeniden tarayın.')}</p>
          {!empty && <Button type="button" variant="outline" size="sm" disabled={rescan.isPending} onClick={() => rescan.mutate(agentId)}>{tx("Yeniden tara")}</Button>}
        </div> : null}
      {rescan.error && (isRescanThrottled(rescan.error) ? <Notice>{failureMessage('rescan_too_soon')}</Notice> : <ErrorNotice error={rescan.error} onRetry={() => rescan.mutate(agentId)} />)}
    </>}
    {agentId && <QueryState isPending={instances.isPending} error={instances.error}>
      {empty ? <Notice tone="info" action={<div className="flex flex-wrap gap-2"><Button type="button" variant="outline" size="sm" disabled={rescan.isPending} onClick={() => rescan.mutate(agentId)}>{tx("Yeniden tara")}</Button>{manualButton}</div>}>{tx("Bu bilgisayarda kullanılabilir veritabanı sunucusu yok.")}</Notice>
        : discovered.length > 0 && <SearchablePicker label={tx("Instance")} value={instanceId} placeholder={tx("Instance seçin")} options={discovered.map(item => ({ value: item.id, label: item.displayName, description: [engineLabels[item.engine], instanceEndpoint(item), canCreateJob(item) ? null : instanceUnusableReason(item)].filter(Boolean).join(' · ') }))}
          onChange={id => { setPickedInstance(id); setPicked([]); const chosen = discovered.find(item => item.id === id); setCredentialFor(chosen && chosen.access !== 'Authenticated' ? id : ''); focusReturn.current = null }} />}
      {unusable.length > 0 && <ul className="space-y-1 text-sm text-muted-foreground">{unusable.map(item => <li key={item.id} className="flex flex-wrap items-center gap-2">
        <span className="min-w-0">{item.displayName}: {instanceUnusableReason(item) ?? ''}</span>
        {item.access !== 'Authenticated' && <Button type="button" variant="link" size="sm" className="h-auto p-0" aria-label={actionName(tx('Bağlantı bilgilerini gir'), item.displayName)} onClick={event => { focusReturn.current = event.currentTarget; setPickedInstance(item.id); setCredentialFor(item.id) }}>{tx("Bağlantı bilgilerini gir")}</Button>}
      </li>)}</ul>}
    </QueryState>}
    {instanceId && <QueryState isPending={detail.isPending} error={detail.error}>
      {instance && <>
        {instance.access !== 'Authenticated' && <Notice tone="warning">{tx("Veritabanlarını listelemek için bağlantı bilgilerini girin.")}{' '}<Button type="button" variant="outline" size="sm" aria-label={actionName(tx('Bağlantı bilgilerini gir'), tx('Seçili sunucu'))} onClick={event => { focusReturn.current = event.currentTarget; setCredentialFor(instance.id) }}>{tx("Bağlantı bilgilerini gir")}</Button></Notice>}
        <DatabaseTable instance={instance} selected={picked} onChange={setPicked} onCredentialsNeeded={name => { setPicked(current => current.includes(name) ? current : [...current, name]); setCredentialFor(instance.id); focusReturn.current = null }} />
        <Button type="button" variant="outline" disabled={names.length === 0} onClick={() => onApply(instance, names)}>{tx("Seçimi uygula")}{names.length > 0 ? ` (${names.length})` : ''}</Button>
        {credentialFor === instance.id && <DiscoveryCredentialDialog key={instance.id} instance={instance} onClose={() => setCredentialFor('')} finalFocus={() => { const node = focusReturn.current; focusReturn.current = null; return node?.isConnected ? node : wrapper.current }} />}
      </>}
    </QueryState>}
    {!empty && manualRow}
  </div>
}
