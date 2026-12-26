import { tx, useLanguage } from '@/lib/i18n'
import { Why } from '@/features/backup-jobs/job-form-fields'
import { RadioField } from '@/components/ui/radio-field'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { BackupFileBrowser } from '@/features/artifacts/backup-file-browser'
import type { BackupArtifact } from '@/features/artifacts/types'

interface FileRestoreWhatStepProps {
  instancePrefix: string
  tenantId: string
  artifact: BackupArtifact
  scope: 'all' | 'selected'
  paths: string[]
  pathsValid: boolean
  onScopeChange: (scope: 'all' | 'selected') => void
  onPathsChange: (paths: string[]) => void
  onBack?: () => void
  onContinue: () => void
}

export function FileRestoreWhatStep({ instancePrefix, tenantId, artifact, scope, paths, pathsValid, onScopeChange, onPathsChange, onBack, onContinue }: FileRestoreWhatStepProps) {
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
              <BackupFileBrowser
                tenantId={tenantId}
                artifact={artifact}
                mode="select"
                selectedPaths={paths}
                onSelectedPathsChange={onPathsChange}
              />
              {!pathsValid && <p className="text-sm text-destructive">{tx('En az bir dosya veya klasör seçin.')}</p>}
            </div>
          )}
          <p className="text-sm text-muted-foreground">{tx("Seçilen klasörlerin altındaki dosyalar da geri yüklenir; arşivdeki göreli dizin yapısı korunur. Arşivde bulunmayan seçimler işlemi durdurur.")}</p>
        </div>
      </Section>

      <div className="flex flex-wrap justify-between gap-3">
        {onBack ? <Button variant="outline" onClick={() => onBack()}>{tx("← Geri")}</Button> : <span />}
        <Button disabled={!pathsValid} onClick={() => onContinue()}>{tx("Devam et →")}</Button>
      </div>
    </div>
  )
}
