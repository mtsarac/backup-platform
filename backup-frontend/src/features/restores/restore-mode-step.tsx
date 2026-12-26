import { useId, type ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { Select, TextInput } from '@/components/ui/text-input'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import type { RestoreMode, RestoreView } from './types'
import { describeError } from '@/lib/api/failure-messages'

interface RestoreModeStepProps {
  instancePrefix: string
  isPg: boolean
  mode: RestoreMode
  targetDatabaseName: string
  databaseNameValid: boolean
  discoveryData: RestoreView | undefined
  discoveryError: unknown
  discoveryQueryError: Error | null
  currentDiscovery: boolean
  discoveryRetryable: boolean
  discoveryStarting: boolean
  discoveryScanning: boolean
  precheckError: unknown
  precheckRetryable: boolean
  precheckBlocked: boolean
  precheckStarting: boolean
  restoreStarting: boolean
  eligibleForRestore: boolean
  targetValid: boolean
  loginPending: boolean
  checkPanel: ReactNode
  target: ReactNode
  onSelectNewDatabase: () => void
  onSelectReplaceExisting: () => void
  onRefreshDiscovery: () => void
  changeDatabaseName: (value: string) => void
  onBack?: () => void
  onContinue: () => void
}

function discoveryMessage(error: unknown) {
  const { banner, what } = describeError(error, 'restore')
  return banner ? tx('Veritabanı listesi alınamadı. Yedekleme bilgisayarı çevrimdışı olabilir; veritabanının adını yazın.') : what
}

export function RestoreModeStep({ instancePrefix, isPg, mode, targetDatabaseName, databaseNameValid, discoveryData, discoveryError, discoveryQueryError, currentDiscovery, discoveryRetryable, discoveryStarting, discoveryScanning, precheckError, precheckRetryable, precheckBlocked, precheckStarting, restoreStarting, eligibleForRestore, targetValid, loginPending, checkPanel, target, onSelectNewDatabase, onSelectReplaceExisting, onRefreshDiscovery, changeDatabaseName, onBack, onContinue }: RestoreModeStepProps) {
  useLanguage()
  const newDescriptionId = useId()
  const replaceDescriptionId = useId()
  return (
    <div className="space-y-5">
      {precheckBlocked && checkPanel}

      <Section title={tx("Nereye ve nasıl geri yüklensin?")}>
        <div className="grid items-start gap-6 lg:grid-cols-2">
          <div className="min-w-0">{target}</div>
          <div className="min-w-0 space-y-3">
          <fieldset className="min-w-0">
            <legend className="mb-2 text-sm font-medium">{tx("Geri yükleme şekli")}</legend>
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-1 xl:grid-cols-2">
              <Button
                type="button"
                wrap
                variant={mode === 'NewDatabase' ? 'secondary' : 'outline'}
                aria-pressed={mode === 'NewDatabase'}
                aria-describedby={newDescriptionId}
                className="w-full min-w-0 shrink flex-col items-start justify-start p-3 text-left"
                onClick={onSelectNewDatabase}
              >
                <p className="w-full break-words font-semibold text-foreground">{tx("Yeni veritabanı")}</p>
                <p id={newDescriptionId} className="w-full break-words text-sm text-muted-foreground">{tx("Mevcut veritabanlarına dokunulmaz.")}</p>
              </Button>

              <Button
                type="button"
                wrap
                variant={mode === 'ReplaceExistingDatabase' ? 'destructive' : 'outline'}
                aria-pressed={mode === 'ReplaceExistingDatabase'}
                aria-describedby={replaceDescriptionId}
                className="w-full min-w-0 shrink flex-col items-start justify-start p-3 text-left"
                disabled={discoveryStarting}
                onClick={onSelectReplaceExisting}
              >
                <p className="w-full break-words font-semibold text-error">{tx("Yerine geç")} <span className="text-sm font-normal">({tx("riskli")})</span></p>
                <p id={replaceDescriptionId} className="w-full break-words text-sm text-muted-foreground">
                  {isPg ? tx('Seçtiğiniz veritabanı yedektekiyle değiştirilir.') : tx('Seçtiğiniz veritabanının içeriği yedektekiyle değiştirilir.')}
                </p>
              </Button>
            </div>
          </fieldset>

          {mode === 'NewDatabase' && (
            <div className="space-y-2">
              <label htmlFor={`${instancePrefix}-new-dbname`} className="block text-sm font-medium">{tx("Yeni veritabanı adı")}<span aria-hidden="true" className="text-error"> *</span></label>
              <TextInput
                id={`${instancePrefix}-new-dbname`}
                value={targetDatabaseName}
                onChange={(e) => changeDatabaseName(e.target.value)}
                placeholder={tx("Yeni veritabanı adı")}
              />
              <p className="text-xs text-muted-foreground">{isPg ? tx('Bu ad hedef sunucuda henüz var olmamalıdır. En fazla 63 UTF-8 bayt.') : tx('Bu ad hedef sunucuda henüz var olmamalıdır.')}</p>
              {!databaseNameValid && isPg && <p role="alert" className="text-xs text-error">{tx("PostgreSQL veritabanı adı zorunludur ve en fazla 63 UTF-8 bayt olabilir.")}</p>}
            </div>
          )}

          {mode === 'ReplaceExistingDatabase' && (
            <div className="space-y-2">
              <Notice tone="warning" title={isPg ? tx("Veri kaybı riski") : `${tx("Veri kaybı riski")}: ${tx('İşlem geri alınamaz.')}`}>
                <p>{tx("Açık bağlantılar kapatılacak ve mevcut veritabanının üzerine yazılacak.")}</p>
                {isPg && <p>{tx('Eski veritabanı kenarda saklanır; kurtarma ve temizlik size aittir.')}</p>}
              </Notice>

              <div className="space-y-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <label htmlFor={`${instancePrefix}-replace-db-select`} className="block text-sm font-medium">{tx("Yerine geçilecek veritabanı")}<span aria-hidden="true" className="text-error"> *</span></label>
                  <Button variant="outline" size="sm" onClick={() => onRefreshDiscovery()} disabled={discoveryScanning || !targetValid || loginPending}>
                    {discoveryScanning ? tx('Taranıyor…') : discoveryRetryable ? tx('Tekrar dene') : tx('Listeyi yenile')}
                  </Button>
                </div>

                {discoveryData?.result?.discovery ? (
                  <Select
                    id={`${instancePrefix}-replace-db-select`}
                    value={targetDatabaseName}
                    onChange={(e) => changeDatabaseName(e.target.value)}
                  >
                    <option value="">{tx("Bir veritabanı seçin")}</option>
                    {(discoveryData.result.discovery.databases ?? []).map((db) => (
                      <option key={db.name} value={db.name} disabled={db.isSystem}>
                        {db.isSystem ? tx('{0} (sistem veritabanı, seçilemez)', { "0": db.name }) : `${db.name} (${db.availability})`}
                      </option>
                    ))}
                  </Select>
                ) : (
                  <TextInput
                    id={`${instancePrefix}-replace-db-select`}
                    value={targetDatabaseName}
                    onChange={(e) => changeDatabaseName(e.target.value)}
                    placeholder={tx("Yerine geçilecek veritabanının adı")}
                  />
                )}
                {(discoveryError != null || (currentDiscovery && discoveryQueryError)) && (
                  <div role="alert" className="text-sm text-error">{discoveryMessage(discoveryError || discoveryQueryError)}</div>
                )}
              </div>
            </div>
          )}
          </div>
        </div>
      </Section>

      {precheckError != null && (
        <ErrorNotice error={precheckError} scope="restore"
          onAction={describeError(precheckError, 'restore').actionKind === 'fixCredentials' ? onBack : undefined}
          onRetry={describeError(precheckError, 'restore').actionKind === 'retry' && eligibleForRestore && targetValid && !loginPending && !precheckStarting && !restoreStarting ? onContinue : undefined} />
      )}

      {!precheckBlocked && checkPanel}

      <div data-sticky-actions={precheckBlocked || undefined} className={cn('flex flex-wrap justify-between gap-3', precheckBlocked && 'sticky bottom-0 border-t border-border bg-background py-3')}>
        {onBack ? <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button> : <span />}
        <Button
          disabled={!eligibleForRestore || !targetValid || loginPending || !databaseNameValid || precheckStarting || restoreStarting || precheckBlocked}
          onClick={() => onContinue()}
        >
          {precheckStarting ? tx('Ön Kontrol Başlatılıyor…') : precheckRetryable ? tx('Tekrar dene') : tx('Devam et →')}
        </Button>
      </div>
    </div>
  )
}
