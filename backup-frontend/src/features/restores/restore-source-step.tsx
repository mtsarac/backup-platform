import { tx, useLanguage } from '@/lib/i18n'
import { Select } from '@/components/ui/text-input'
import { Link } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useTenant } from '@/features/tenancy/use-tenant'
import { actionLabel, describeFailure } from '@/lib/api/failure-messages'
import { statusLabel } from '@/lib/status'
import type { ReactNode } from 'react'
import type { RestoreTargetAgent, RestoreTargetsResponse } from './types'

interface RestoreSourceStepProps {
  instancePrefix: string
  description: ReactNode
  targets: RestoreTargetsResponse
  agent: RestoreTargetAgent | undefined
  selectedAgentId: string
  eligible: boolean
  onAgentChange: (agentId: string) => void
  onContinue: () => void
}

export function RestoreSourceStep({ instancePrefix, description, targets, agent, selectedAgentId, eligible, onAgentChange, onContinue }: RestoreSourceStepProps) {
  useLanguage()
  const { tenantId } = useTenant()
  return (
    <div className="space-y-5">
      <Section title={tx("Hangi yedekleme bilgisayarı geri yüklesin?")} description={description}>
        <div className="space-y-3">
          <label htmlFor={`${instancePrefix}-agent`} className="block text-sm font-medium">{tx("Yedekleme bilgisayarı")}</label>
          <Select
            id={`${instancePrefix}-agent`}
            value={selectedAgentId}
            onChange={(e) => onAgentChange(e.target.value)}
          >
            <option value="">{tx("Yedekleme bilgisayarı seçin")}</option>
            {targets.agents.map((item) => (
              <option key={item.agentId} value={item.agentId}>
                {item.hostName ?? item.agentId} ({statusLabel('agent', item.connectivity)}) - {item.canRestore ? tx('Geri yüklemeyi destekliyor') : tx('Geri yükleme desteği yok')}
              </option>
            ))}
          </Select>

          {agent && (eligible
            ? <Notice tone="success">
              <p>{tx("Bu bilgisayar bu yedek dosyasına ulaşabilir.")}</p>
              <p className="text-xs text-muted-foreground">{agent.sourceAccess === 'AgentLocal'
                ? tx('Yedek yalnızca bu bilgisayarın kendi diskinde olduğu için geri yüklemeyi başka bir bilgisayar yapamaz.')
                : tx('Bilgisayar veya hedef değişirse geri yükleme kendiliğinden yeniden başlamaz.')}</p>
            </Notice>
            : <ErrorNotice title={tx("Bu bilgisayar seçilemez veya yedek dosyasına ulaşamaz:")} failureCode={agent.rejectionCode} scope="restore" control={describeFailure(agent.rejectionCode, 'restore').actionKind === 'checkComputer' ? <Link className={buttonVariants({ variant: 'outline' })} to={`/tenants/${tenantId}/agents/${agent.agentId}`}>{actionLabel('checkComputer')}</Link> : undefined} />)}
          {agent && <TechnicalDetails items={[
            { label: tx('Yedekleme bilgisayarı kimliği'), value: agent.agentId },
            ...(agent.sourceAccess ? [{ label: tx('Yedek erişim yolu'), value: agent.sourceAccess }] : []),
          ]} />}
        </div>
      </Section>

      <div className="flex justify-end gap-3">
        <Button disabled={!eligible} onClick={() => onContinue()}>{tx("Devam et →")}</Button>
      </div>
    </div>
  )
}
