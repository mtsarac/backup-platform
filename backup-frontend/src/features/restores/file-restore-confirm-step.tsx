import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { ApiError } from '@/lib/api/client'
import { describeStartFailure } from './presentation'
import { PrecheckResults } from './precheck-results'
import type { RestoreTargetAgent, RestoreView } from './types'

interface FileRestoreConfirmStepProps {
  agent: RestoreTargetAgent | undefined
  agentId: string
  readyRestorePath?: string | null
  scope: 'all' | 'selected'
  paths: string[]
  precheckData: RestoreView | undefined
  precheckPassed: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  executionError: unknown
  executionRetryable: boolean
  eligible: boolean
  onRecheck: () => void
  onBack: () => void
  onStart: () => void
}

export function FileRestoreConfirmStep({ agent, agentId, readyRestorePath, scope, paths, precheckData, precheckPassed, precheckStarting, restoreStarting, executionError, executionRetryable, eligible, onRecheck, onBack, onStart }: FileRestoreConfirmStepProps) {
  useLanguage()
  const retryLabel = executionRetryable ? tx('Tekrar dene') : undefined
  const failure = describeStartFailure(executionError)

  return (
    <div className="space-y-4">
      <div className="grid items-start gap-4 lg:grid-cols-2">
      <Section title={tx("Onay")} description={tx("Bilgileri kontrol edin. Onayınızdan sonra seçtiğiniz yedekleme bilgisayarı geri yüklemeyi başlatır.")}>
        <div className="space-y-4">
          <Facts>
            <Fact label={tx("Yedekleme bilgisayarı")}>{agent?.hostName ?? agentId}</Fact>
            <Fact label={tx('Hazır klasör')}>{readyRestorePath}</Fact>
            <Fact label={tx("Geri yükleme kapsamı")}>{scope === 'all' ? tx('Tüm dosya ve klasörler') : paths.join(', ')}</Fact>
            <Fact label={tx("Ön kontrol")}>{precheckPassed ? tx('Geçti') : tx('Başarılı ön kontrol bekleniyor')}</Fact>
          </Facts>
          <TechnicalDetails items={[
            { label: tx('Yedekleme bilgisayarı kimliği'), value: agentId },
            { label: tx('Dosya ve manifest bütünlüğü (SHA-256)'), value: tx('Zorunlu') },
          ]} />
        </div>
      </Section>
      {precheckData && <Section title={tx("Ön kontrol")}>
        <PrecheckResults data={precheckData} failed={false} passed={precheckPassed} fileArchive onRecheck={onRecheck} recheckDisabled={precheckStarting || restoreStarting} />
      </Section>}
      </div>
      {failure && (failure instanceof ApiError ? <ErrorNotice error={failure} scope="restore" /> : <ErrorNotice {...failure} />)}

      <div className="flex flex-wrap justify-between gap-3">
        <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button>
        <Button disabled={!eligible || !precheckPassed || precheckStarting || restoreStarting}
          onClick={() => onStart()}>
          {restoreStarting ? tx('Geri Yükleme Başlatılıyor…') : retryLabel ?? tx('Dosyaları geri yükle')}
        </Button>
      </div>
    </div>
  )
}
