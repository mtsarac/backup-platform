import type { ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { CheckField } from '@/components/ui/check-field'
import { tx, useLanguage } from '@/lib/i18n'
import { RadioField } from '@/components/ui/radio-field'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { describeError } from '@/lib/api/failure-messages'
import type { RestoreTargetAgent } from './types'

interface FileRestoreTargetStepProps {
  instancePrefix: string
  originalAgent: RestoreTargetAgent | undefined
  original: boolean
  overwrite: boolean
  readyRestorePath?: string | null
  precheckError: unknown
  precheckRetryable: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  canCheck: boolean
  checkPanel: ReactNode
  originalRightIssue?: string
  precheckBlocked?: boolean
  onLocationChange: (location: 'original' | 'alternate') => void
  onOverwriteChange: (overwrite: boolean) => void
  onBack: () => void
  onContinue: () => void
}

export function FileRestoreTargetStep({ instancePrefix, originalAgent, original, overwrite, readyRestorePath, precheckError, precheckRetryable, precheckStarting, restoreStarting, canCheck, checkPanel, precheckBlocked, originalRightIssue, onLocationChange, onOverwriteChange, onBack, onContinue }: FileRestoreTargetStepProps) {
  useLanguage()
  return (
    <div className="space-y-4">
      {precheckBlocked && checkPanel}

      <Section title={tx("Dosyalar nereye geri konsun?")}>
        <div className="space-y-4">
          <fieldset className="space-y-3">
            <legend className="sr-only">{tx("Geri yükleme konumu")}</legend>
            <div>
              <RadioField label={tx("Özgün konum")} name={`${instancePrefix}-location`} aria-describedby={`${instancePrefix}-original-hint`} checked={original} disabled={!originalAgent} onChange={() => onLocationChange('original')} />
              <p id={`${instancePrefix}-original-hint`} className="ml-6 text-sm text-muted-foreground">{tx("Dosyalar yedeklendikleri yere geri konur. Yedekleme programının o klasöre yazma izni olmalıdır; izin yoksa kurulumda --write-roots DIR ile verilir.")}</p>
              {original && originalRightIssue && <p role="status" className="ml-6 text-sm text-muted-foreground">{originalRightIssue}</p>}
            </div>
            <div>
              <RadioField label={tx("Alternatif konum")} name={`${instancePrefix}-location`} aria-describedby={`${instancePrefix}-alternate-hint`} checked={!original} onChange={() => onLocationChange('alternate')} />
              <p id={`${instancePrefix}-alternate-hint`} className="ml-6 text-sm text-muted-foreground">
                {tx('Dosyalar yedekleme programının hazır geri yükleme klasörüne konur; yedeklendikleri yerdeki dosyalara dokunulmaz. Yönetici dosyaları buradan taşır.')}
                {readyRestorePath && <code className="mt-1 block break-all font-mono text-xs text-foreground">{readyRestorePath}</code>}
              </p>
            </div>
          </fieldset>
          {!originalAgent && <p className="text-sm text-muted-foreground">{tx("Özgün konum için kaynak işin Agent eşlemesi ve uygun bir Agent gerekir. Alternatif konum kullanabilirsiniz.")}</p>}
          <div className="space-y-3">
            <CheckField label={tx("Mevcut dosyaların üzerine yazmaya izin ver")} aria-describedby={`${instancePrefix}-overwrite-hint`} checked={overwrite} onChange={(event) => onOverwriteChange(event.target.checked)} />
            <p id={`${instancePrefix}-overwrite-hint`} className="ml-6 text-sm text-muted-foreground">{tx("İşaretlemezseniz hedefteki mevcut dosyaların üzerine yazılmaz. Dosya izinleri, zaman damgaları ve bütünlük korunur.")}</p>
            {overwrite && <Notice tone="warning" title={tx("Veri kaybı riski")}>
              <p>{tx("Hedefteki çakışan dosyalar değiştirilecektir. Başlatmadan önce konumu ve kapsamı kontrol edin.")}</p>
              <p className="mt-1">{tx("Başlatmadan önce adı yazarak onaylamanız istenecek.")}</p>
            </Notice>}
          </div>
        </div>
      </Section>

      {!precheckBlocked && checkPanel}
      {precheckError != null && <ErrorNotice error={precheckError} scope="restore" onRetry={describeError(precheckError, 'restore').actionKind === 'retry' && canCheck && !precheckStarting && !restoreStarting ? onContinue : undefined} />}

      <div data-sticky-actions={precheckBlocked || undefined} className={cn('flex flex-wrap justify-between gap-3', precheckBlocked && 'sticky bottom-0 border-t border-border bg-background py-3')}>
        <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button>
        <Button disabled={!canCheck || precheckStarting || restoreStarting} onClick={() => onContinue()}>
          {precheckStarting ? tx('Ön kontrol çalışıyor…') : precheckRetryable ? tx('Tekrar dene') : tx('Devam et →')}
        </Button>
      </div>
    </div>
  )
}
