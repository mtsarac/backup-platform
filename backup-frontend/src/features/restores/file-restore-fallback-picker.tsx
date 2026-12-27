import { tx, useLanguage } from '@/lib/i18n'
import { CheckField } from '@/components/ui/check-field'
import { Notice } from '@/components/ui/notice'
import { FileTreePicker } from '@/features/file-browsing/file-tree-picker'

export function FileRestoreFallbackPicker({ agentId, reference, sourcePaths, paths, onPathsChange }: {
  agentId: string
  reference: string
  sourcePaths: readonly string[]
  paths: readonly string[]
  onPathsChange: (paths: string[]) => void
}) {
  useLanguage()
  const toggle = (path: string) => onPathsChange(paths.includes(path) ? paths.filter(item => item !== path) : [...paths, path])
  return <div className="space-y-3">
    <Notice tone="info">{tx('Bu yedeğin içeriği sunucudan listelenemediği için tek tek dosyalar seçilemez; yedeklenen klasörlerden seçim yapabilirsiniz.')}</Notice>
    <fieldset className="space-y-2 rounded-lg border border-border p-3">
      <legend className="text-sm font-medium text-foreground">{tx('Yedeklenen klasörler')}</legend>
      {sourcePaths.map(path => <CheckField key={path} label={path === '.' ? tx('Kök klasör') : path} checked={paths.includes(path)} onChange={() => toggle(path)} />)}
    </fieldset>
    {agentId && <>
      <p className="text-sm font-medium text-foreground">{tx('Bilgisayardaki klasörler')}</p>
      <FileTreePicker agentId={agentId} reference={reference} onReferenceChange={() => {}}
        selectedPaths={paths} onSelectedChange={onPathsChange} />
    </>}
  </div>
}
