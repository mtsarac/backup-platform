import { tx, useLanguage } from '@/lib/i18n'
import { CheckField } from '@/components/ui/check-field'
import { Notice } from '@/components/ui/notice'
import { FileTreePicker } from '@/features/file-browsing/file-tree-picker'

export function FileRestoreFallbackPicker({ agentId, reference, sourcePaths, paths, outOfScope, onPathsChange }: {
  agentId: string
  reference: string
  sourcePaths: readonly string[]
  paths: readonly string[]
  outOfScope: boolean
  onPathsChange: (paths: string[]) => void
}) {
  useLanguage()
  const toggle = (path: string) => onPathsChange(paths.includes(path) ? paths.filter(item => item !== path) : [...paths, path])
  return <div className="space-y-3">
    <Notice tone="info">{tx('Bu yedeğin içi buradan görüntülenemiyor. Yedeklenen klasörlerden seçin.')}</Notice>
    <fieldset className="space-y-2 rounded-lg border border-border p-3">
      <legend className="text-sm font-medium text-foreground">{tx('Yedeklenen klasörler')}</legend>
      {sourcePaths.map(path => <CheckField key={path} label={path} checked={paths.includes(path)} onChange={() => toggle(path)} />)}
    </fieldset>
    {outOfScope && <p role="alert" className="text-sm text-destructive">{tx('Seçtiğiniz öğe yedeğin kapsamında değil. Yalnızca yedeklenen klasörlerden seçin.')}</p>}
    {agentId && <>
      <p className="text-sm font-medium text-foreground">{tx('Bilgisayardaki klasörler')}</p>
      <FileTreePicker agentId={agentId} reference={reference} onReferenceChange={() => {}}
        selectedPaths={paths} onSelectedChange={onPathsChange} />
    </>}
  </div>
}
