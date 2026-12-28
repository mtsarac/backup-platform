import type { ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { describeError } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'

interface FileRestoreTargetStepProps {
  readyRestorePath?: string | null
  precheckError: unknown
  precheckRetryable: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  canCheck: boolean
  checkPanel: ReactNode
  precheckBlocked?: boolean
  onBack: () => void
  onContinue: () => void
}

export function FileRestoreTargetStep({ readyRestorePath, precheckError, precheckRetryable, precheckStarting, restoreStarting, canCheck, checkPanel, precheckBlocked, onBack, onContinue }: FileRestoreTargetStepProps) {
  useLanguage()
  return (
    <div className="space-y-4">
      {precheckBlocked && checkPanel}

      <Section title={tx("Dosyalar nereye geri konsun?")}>
        <p className="text-sm text-muted-foreground">{tx('Dosyalar yedekleme programının hazır geri yükleme klasörüne konur; yedeklendikleri yerdeki dosyalara dokunulmaz. Yönetici dosyaları buradan kopyalar.')}</p>
        {readyRestorePath && <p className="mt-2 text-sm text-muted-foreground">{tx('Hazır klasör')}: <code className="break-all font-mono text-xs text-foreground">{readyRestorePath}</code></p>}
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
