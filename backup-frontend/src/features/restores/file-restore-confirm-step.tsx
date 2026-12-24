import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { ApiError } from '@/lib/api/client'
import { describeStartFailure } from './presentation'
import { PrecheckResults } from './precheck-results'
import type { RestoreTargetAgent, RestoreView } from './types'

interface FileRestoreConfirmStepProps {
  agent: RestoreTargetAgent | undefined
  agentId: string
  original: boolean
  name: string
  scope: 'all' | 'selected'
  paths: string[]
  overwrite: boolean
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

export function FileRestoreConfirmStep({ agent, agentId, original, name, scope, paths, overwrite, precheckData, precheckPassed, precheckStarting, restoreStarting, executionError, executionRetryable, eligible, onRecheck, onBack, onStart }: FileRestoreConfirmStepProps) {
  useLanguage()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const retryLabel = executionRetryable ? tx('Tekrar dene') : undefined
  const failure = describeStartFailure(executionError)

  return (
    <div className="space-y-4">
      <div className="grid items-start gap-4 lg:grid-cols-2">
      <Section card title={tx("Onay")} description={tx("Bilgileri kontrol edin. Onayınızdan sonra seçtiğiniz yedekleme bilgisayarı geri yüklemeyi başlatır.")}>
        <div className="space-y-4">
          <Facts>
            <Fact label={tx("Yedekleme bilgisayarı")}>{agent?.hostName ?? agentId}</Fact>
            <Fact label={tx("Geri yükleme konumu")}>{original ? tx('Özgün konum') : tx('Alternatif konum')}</Fact>
            <Fact label={tx("Geri yükleme kapsamı")}>{scope === 'all' ? tx('Tüm dosya ve klasörler') : paths.join(', ')}</Fact>
            <Fact label={tx("Mevcut dosyalar")}>{overwrite ? tx('Üzerine yazılır') : tx('Üzerine yazılmaz')}</Fact>
            <Fact label={tx("Ön kontrol")}>{precheckPassed ? tx('Geçti') : tx('Başarılı ön kontrol bekleniyor')}</Fact>
          </Facts>
          {overwrite && <Notice tone="warning" title={tx("Mevcut dosyaların üzerine yazılacak")}>
            <p>{tx("Hedefteki çakışan dosyalar değiştirilecektir. Başlatmadan önce konumu ve kapsamı kontrol edin.")}</p>
            <p className="mt-1">{tx("Başlatmadan önce adı yazarak onaylamanız istenecek.")}</p>
          </Notice>}
          <TechnicalDetails items={[
            { label: tx('Yedekleme bilgisayarı kimliği'), value: agentId },
            { label: tx('Dosya ve manifest bütünlüğü (SHA-256)'), value: tx('Zorunlu') },
          ]} />
        </div>
      </Section>
      {precheckData && <Section card title={tx("Ön kontrol")}>
        <PrecheckResults data={precheckData} failed={false} passed={precheckPassed} fileArchive onRecheck={onRecheck} recheckDisabled={precheckStarting || restoreStarting} />
      </Section>}
      </div>
      {failure && !confirmOpen && (failure instanceof ApiError ? <ErrorNotice error={failure} scope="restore" /> : <ErrorNotice {...failure} />)}

      <div className="flex flex-wrap justify-between gap-3">
        <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button>
        <Button variant={overwrite ? 'destructive' : 'default'} disabled={!eligible || !precheckPassed || precheckStarting || restoreStarting}
          onClick={() => (overwrite ? setConfirmOpen(true) : onStart())}>
          {restoreStarting ? tx('Geri Yükleme Başlatılıyor…') : retryLabel ?? tx('Dosyaları geri yükle')}
        </Button>
      </div>

      {overwrite && <ConfirmDialog
        destructive
        open={confirmOpen}
        onClose={() => setConfirmOpen(false)}
        title={tx("Mevcut dosyaların üzerine yazılsın mı?")}
        consequence={{
          what: tx('Hedefteki çakışan dosyalar yedekteki sürümleriyle değiştirilir.'),
          who: tx('Bu dosyaları kullanan herkes ve uygulama etkilenir.'),
          reversible: tx('Hayır. Üzerine yazılan dosyaların eski sürümleri geri getirilemez.'),
        }}
        name={name}
        pending={restoreStarting}
        error={failure}
        errorScope="restore"
        onConfirm={onStart}
        confirmLabel={retryLabel ?? tx("Üzerine yaz ve geri yükle")}
      />}
    </div>
  )
}
