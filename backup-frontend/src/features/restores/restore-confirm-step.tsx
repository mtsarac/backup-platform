import { useState, type ReactNode } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Facts, Section } from '@/components/ui/section'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { describeStartFailure } from './presentation'
import { PrecheckResults } from './precheck-results'
import type { RestoreView } from './types'
import { ApiError } from '@/lib/api/client'

interface RestoreConfirmStepProps {
  agentId: string
  facts: ReactNode
  replace?: { databaseName: string; isPg: boolean }
  extraTechnical?: readonly TechnicalItem[]
  fileArchive?: boolean
  precheckData: RestoreView | undefined
  precheckPassed: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  executionError: unknown
  executionRetryable: boolean
  eligible: boolean
  startLabel: string
  onRecheck: () => void
  onBack: () => void
  onStart: () => void
}

export function RestoreConfirmStep({ agentId, facts, replace, extraTechnical = [], fileArchive, precheckData, precheckPassed, precheckStarting, restoreStarting, executionError, executionRetryable, eligible, startLabel, onRecheck, onBack, onStart }: RestoreConfirmStepProps) {
  useLanguage()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const retryLabel = executionRetryable ? tx('Tekrar dene') : undefined
  const failure = describeStartFailure(executionError)
  const databaseName = replace?.databaseName.trim() ?? ''
  const isPg = Boolean(replace?.isPg)

  function start() {
    if (replace) setConfirmOpen(true)
    else onStart()
  }

  return (
    <div className="space-y-4">
      <div className="grid items-start gap-4 lg:grid-cols-2">
      <Section title={tx("Onay")} description={tx("Bilgileri kontrol edin. Onayınızdan sonra seçtiğiniz yedekleme bilgisayarı geri yüklemeyi başlatır.")}>
        <div className="space-y-4">
          <Facts>{facts}</Facts>
          {replace && <Notice tone="warning" title={tx("Mevcut veritabanının yerine geçilecek")}>
            <p>{isPg
              ? tx('Mevcut veritabanı silinmez; yedek olarak kenara alınır ve yerine doğrulanmış kopya konur. Eski veritabanını temizlemek sizin sorumluluğunuzdadır.')
              : tx('Seçtiğiniz veritabanındaki güncel veriler kalıcı olarak kaybolur. İşlem geri alınamaz; iptal etmek eski içeriği geri getirmez.')}</p>
            <p className="mt-1">{tx("Başlatmadan önce veritabanı adını yazarak onaylamanız istenecek.")}</p>
          </Notice>}
          <TechnicalDetails items={[
            { label: tx('Yedekleme bilgisayarı kimliği'), value: agentId },
            ...extraTechnical,
          ]} />
        </div>
      </Section>
      {precheckData && <Section title={tx("Ön kontrol")}>
        <PrecheckResults data={precheckData} failed={false} passed={precheckPassed} fileArchive={fileArchive} onRecheck={onRecheck} recheckDisabled={precheckStarting || restoreStarting} />
      </Section>}
      </div>
      {failure && !confirmOpen && (failure instanceof ApiError ? <ErrorNotice error={failure} scope="restore" /> : <ErrorNotice {...failure} />)}

      <div className="flex flex-wrap justify-between gap-3">
        <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button>
        <Button
          variant={replace ? 'destructive' : 'default'}
          disabled={!eligible || !precheckPassed || precheckStarting || restoreStarting}
          onClick={start}
        >
          {restoreStarting ? tx('Geri yükleme başlatılıyor…') : retryLabel ?? startLabel}
        </Button>
      </div>

      {replace && <ConfirmDialog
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
