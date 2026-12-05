import { tx, useLanguage } from '@/lib/i18n'
import { Select } from '@/components/ui/text-input'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { Why } from '@/features/backup-jobs/job-form-fields'
import { TechnicalDetails } from '@/components/ui/technical-details'
import type { RestoreTargetAgent, RestoreTargetsResponse } from './types'
import { statusLabel } from '@/lib/status'

interface RestoreSourceStepProps {
  instancePrefix: string
  engineName: string
  targets: RestoreTargetsResponse
  activeAgent: RestoreTargetAgent | undefined
  selectedAgentId: string
  eligibleForRestore: boolean
  invalidateDiscovery: () => void
  setSelectedAgentId: (id: string) => void
  onContinue: () => void
}

/** The backup file is fixed by the page; what is chosen here is the backup computer that can read it. */
export function RestoreSourceStep({ instancePrefix, engineName, targets, activeAgent, selectedAgentId, eligibleForRestore, invalidateDiscovery, setSelectedAgentId, onContinue }: RestoreSourceStepProps) {
  useLanguage()
  return (
    <div className="space-y-5">
      <Section title={tx("Hangi yedekleme bilgisayarı geri yüklesin?")} description={<Why>{tx("Yedek dosyasını alıp {0} sunucusuna aktaracak yedekleme bilgisayarını seçmeniz gerekir.", { "0": engineName })}</Why>}>
        <div className="space-y-3">
          <label htmlFor={`${instancePrefix}-agent`} className="block text-sm font-medium">{tx("Yedekleme bilgisayarı")}</label>
          <Select
            id={`${instancePrefix}-agent`}
            value={selectedAgentId}
            onChange={(e) => { invalidateDiscovery(); setSelectedAgentId(e.target.value) }}
          >
            {targets.agents.map((ag) => (
              <option key={ag.agentId} value={ag.agentId}>
                {ag.hostName ?? ag.agentId} ({statusLabel('agent', ag.connectivity)}) — {ag.canRestore ? tx('Geri yüklemeyi destekliyor') : tx('Geri yükleme desteği yok')}
              </option>
            ))}
          </Select>

          {activeAgent && (activeAgent.sourceEligible && activeAgent.canRestore
            ? <Notice tone="success">
              <p>{tx("Bu bilgisayar bu yedek dosyasına ulaşabilir.")}</p>
              <p className="text-xs text-muted-foreground">{activeAgent.sourceAccess === 'AgentLocal'
                ? tx('Yedek yalnızca bu bilgisayarın kendi diskinde olduğu için geri yüklemeyi başka bir bilgisayar yapamaz.')
                : tx('Bilgisayar veya hedef değişirse geri yükleme kendiliğinden yeniden başlamaz.')}</p>
            </Notice>
            : <ErrorNotice title={tx("Bu bilgisayar seçilemez veya yedek dosyasına ulaşamaz:")} failureCode={activeAgent.rejectionCode} scope="restore" />)}
          {activeAgent && <TechnicalDetails items={[
            { label: tx('Yedekleme bilgisayarı kimliği'), value: activeAgent.agentId },
            ...(activeAgent.sourceAccess ? [{ label: tx('Yedek erişim yolu'), value: activeAgent.sourceAccess }] : []),
          ]} />}
        </div>
      </Section>

      <div className="flex justify-end gap-3">
        <Button disabled={!eligibleForRestore} onClick={() => onContinue()}>{tx("Devam et →")}</Button>
      </div>
    </div>
  )
}
