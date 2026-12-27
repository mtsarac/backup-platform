import { tx, useLanguage } from '@/lib/i18n'
import { Why } from '@/features/backup-jobs/job-form-fields'
import { RadioField } from '@/components/ui/radio-field'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { BackupFileBrowser } from '@/features/artifacts/backup-file-browser'
import { FileRestoreFallbackPicker } from './file-restore-fallback-picker'
import type { BackupArtifact } from '@/features/artifacts/types'

interface FileRestoreWhatStepProps {
  instancePrefix: string
  tenantId: string
  artifact: BackupArtifact
  scope: 'all' | 'selected'
  paths: string[]
  pathsValid: boolean
  fallback: boolean
  outOfScope: boolean
  sourcePaths: readonly string[]
  sourceReference: string
  sourceAgentId: string
  onScopeChange: (scope: 'all' | 'selected') => void
  onPathsChange: (paths: string[]) => void
  onBrowseUnavailable: (unavailable: boolean) => void
  onBack?: () => void
  onContinue: () => void
}

export function FileRestoreWhatStep({ instancePrefix, tenantId, artifact, scope, paths, pathsValid, fallback, outOfScope, sourcePaths, sourceReference, sourceAgentId, onScopeChange, onPathsChange, onBrowseUnavailable, onBack, onContinue }: FileRestoreWhatStepProps) {
  useLanguage()
  return (
    <div className="space-y-5">
      <Section title={tx("Hangi dosyalar geri yüklensin?")} description={<Why>{tx("Yedeğin tamamını ya da yalnızca ihtiyacınız olan dosya ve klasörleri geri yükleyebilirsiniz.")}</Why>}>
        <div className="space-y-4">
          <fieldset className="flex flex-wrap gap-4">
            <legend className="sr-only">{tx("Geri yükleme kapsamı")}</legend>
            <RadioField label={tx("Tüm dosya ve klasörler")} name={`${instancePrefix}-scope`} checked={scope === 'all'} onChange={() => onScopeChange('all')} />
            <RadioField label={tx("Seçili dosya ve klasörler")} name={`${instancePrefix}-scope`} checked={scope === 'selected'} onChange={() => onScopeChange('selected')} />
          </fieldset>
          {scope === 'selected' && (
            <div className="space-y-2">
              {fallback
                ? <FileRestoreFallbackPicker agentId={sourceAgentId} reference={sourceReference} sourcePaths={sourcePaths} paths={paths} onPathsChange={onPathsChange} />
                : <BackupFileBrowser tenantId={tenantId} artifact={artifact} mode="select" selectedPaths={paths} onSelectedPathsChange={onPathsChange} onBrowseUnavailable={onBrowseUnavailable} />}
              {!pathsValid && (
                <p role="alert" className="text-sm text-destructive">
                  {outOfScope
                    ? tx('Seçtiğiniz öğe yedeğin kapsamında değil. Yalnızca yedeklenen klasörlerden seçin.')
                    : paths.length > 256
                      ? tx('En fazla 256 öğe seçebilirsiniz; klasörün tamamını seçmeyi deneyin.')
                      : tx('En az bir dosya veya klasör seçin.')}
                </p>
              )}
            </div>
          )}
          <p className="text-sm text-muted-foreground">{tx("Seçtiğiniz klasörlerin içindeki her şey, klasör düzeniyle birlikte geri yüklenir.")}</p>
        </div>
      </Section>

      <div className="flex flex-wrap justify-between gap-3">
        {onBack ? <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button> : <span />}
        <Button disabled={!pathsValid} onClick={() => onContinue()}>{tx("Devam et →")}</Button>
      </div>
    </div>
  )
}
