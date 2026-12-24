import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { describeStartFailure, restoreModeLabel } from './presentation'
import { PrecheckResults } from './precheck-results'
import type { RestoreMode, RestoreTarget, RestoreTargetAgent, RestoreView } from './types'
import { ApiError } from '@/lib/api/client'

interface RestoreConfirmStepProps {
  isPg: boolean
  mode: RestoreMode
  targetDatabaseName: string
  activeAgent: RestoreTargetAgent | undefined
  selectedAgentId: string
  effectiveTarget: RestoreTarget
  precheckData: RestoreView | undefined
  precheckPassed: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  executionError: unknown
  executionRetryable: boolean
  eligibleForRestore: boolean
  onRecheck: () => void
  onBack: () => void
  onStart: () => void
}

export function RestoreConfirmStep({ isPg, mode, targetDatabaseName, activeAgent, selectedAgentId, effectiveTarget, precheckData, precheckPassed, precheckStarting, restoreStarting, executionError, executionRetryable, eligibleForRestore, onRecheck, onBack, onStart }: RestoreConfirmStepProps) {
  useLanguage()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const replacing = mode === 'ReplaceExistingDatabase'
  const databaseName = targetDatabaseName.trim()
  const retryLabel = executionRetryable ? tx('Tekrar dene') : undefined
  const failure = describeStartFailure(executionError)

  function start() {
    if (replacing) setConfirmOpen(true)
    else onStart()
  }

  return (
    <div className="space-y-5">
      <div className="grid items-start gap-4 lg:grid-cols-2">
      <Section card title={tx("Onay")} description={tx("Bilgileri kontrol edin. Onayınızdan sonra seçtiğiniz yedekleme bilgisayarı geri yüklemeyi başlatır.")}>
        <div className="space-y-4">
          <Facts>
            <Fact label={tx("Hedef sunucu")}>{effectiveTarget.host}{effectiveTarget.port ? `:${effectiveTarget.port}` : ''}</Fact>
            <Fact label={tx("Geri yüklenecek veritabanı")}>{databaseName}</Fact>
            <Fact label={tx("Yedekleme bilgisayarı")}>{activeAgent?.hostName ?? selectedAgentId}</Fact>
            <Fact label={tx("Yöntem")}>{restoreModeLabel(mode)}</Fact>
            <Fact label={tx("Ön kontrol")}>{precheckPassed ? tx('Geçti') : tx('Başarılı ön kontrol bekleniyor')}</Fact>
          </Facts>
          {replacing && <Notice tone="warning" title={tx("Mevcut veritabanının yerine geçilecek")}>
            <p>{isPg
              ? tx('Mevcut veritabanı silinmez; yedek olarak kenara alınır ve yerine doğrulanmış kopya konur. Eski veritabanını temizlemek sizin sorumluluğunuzdadır.')
              : tx('Seçtiğiniz veritabanındaki güncel veriler kalıcı olarak kaybolur. İşlem geri alınamaz; iptal etmek eski içeriği geri getirmez.')}</p>
            <p className="mt-1">{tx("Başlatmadan önce veritabanı adını yazarak onaylamanız istenecek.")}</p>
          </Notice>}
          <TechnicalDetails items={[{ label: tx('Yedekleme bilgisayarı kimliği'), value: selectedAgentId }]} />
        </div>
      </Section>
      {precheckData && <Section card title={tx("Ön kontrol")}>
        <PrecheckResults data={precheckData} failed={false} passed={precheckPassed} onRecheck={onRecheck} recheckDisabled={precheckStarting || restoreStarting} />
      </Section>}
      </div>
      {failure && !confirmOpen && (failure instanceof ApiError ? <ErrorNotice error={failure} scope="restore" /> : <ErrorNotice {...failure} />)}

      <div className="flex flex-wrap justify-between gap-3">
        <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button>
        <Button
          variant={replacing ? 'destructive' : 'default'}
          disabled={!eligibleForRestore || !precheckPassed || precheckStarting || restoreStarting}
          onClick={start}
        >
          {restoreStarting ? tx('Geri yükleme başlatılıyor…') : retryLabel ?? tx("Geri yüklemeyi başlat")}
        </Button>
      </div>

      {replacing && <ConfirmDialog
        destructive
        open={confirmOpen}
        onClose={() => setConfirmOpen(false)}
        title={tx("Mevcut veritabanı değiştirilsin mi?")}
        consequence={{
          what: isPg
            ? tx('{0} veritabanı yedekteki verilerle değiştirilir; eski veritabanı silinmeden kenara alınır.', { "0": databaseName })
            : tx('{0} veritabanındaki güncel veriler silinir ve yedekteki verilerle değiştirilir.', { "0": databaseName }),
          who: tx('Bu veritabanını kullanan herkes ve uygulama etkilenir.'),
          reversible: isPg
            ? tx('Kısmen: eski veritabanı kenarda kalır, ancak geri almak elle yapılır.')
            : tx('Hayır. Eski veriler geri getirilemez.'),
        }}
        name={databaseName}
        pending={restoreStarting}
        error={failure}
        errorScope="restore"
        onConfirm={onStart}
        confirmLabel={retryLabel ?? tx("Üzerine yaz ve geri yükle")}
      />}
    </div>
  )
}
