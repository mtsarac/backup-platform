import { tx, useLanguage } from '@/lib/i18n'
import { Field } from '@/components/ui/field'
import { TextInput } from '@/components/ui/text-input'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { isOverrideKind, type OverrideDraft } from './override-draft'
import { overrideKinds, type OverrideKind } from './types'

const kindLabels: Record<OverrideKind, string> = { get none() { return tx("Yok (plan limiti geçerli)") }, get limited() { return tx("Sınırlı (GB)") }, get unlimited() { return tx("Limitsiz") } }

export function OverrideFields({ draft, onChange, error, legend = tx('Depolama limiti override') }: { draft: OverrideDraft; onChange: (draft: OverrideDraft) => void; error?: string; legend?: string }) {
  useLanguage()
  return <div className="space-y-4">
    <SearchablePicker label={legend} value={draft.kind} options={overrideKinds.map((kind) => ({ value: kind, label: kindLabels[kind] }))}
      onChange={(value) => { if (isOverrideKind(value)) onChange({ ...draft, kind: value }) }} />
    {draft.kind === 'limited' && <Field label={tx("Override boyutu (GB)")} hint={tx("1 GB = 1.000.000.000 bayt (ondalık). En fazla 3 ondalık basamak.")} error={error} required>
      {(control) => <TextInput {...control} inputMode="decimal" required value={draft.gb} onChange={(event) => onChange({ ...draft, gb: event.target.value })} />}
    </Field>}
  </div>
}
