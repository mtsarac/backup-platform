import { tx } from '@/lib/i18n'
import { Select } from '@/components/ui/text-input'
import { CheckField } from '@/components/ui/check-field'
import { Field } from '@/components/ui/field'
import { TextInput } from '@/components/ui/text-input'

export type FieldErrors = Record<string, string>

export function fieldKit(errors: FieldErrors) {
  const error = (name: string) => errors[name] ?? errors[name.replace(/^schedule\./, '')] ?? errors[name.split('.').at(-1) ?? name]
  return {
    withErrors: (...names: string[]) => names.some(item => errors[item]),
    text: (name: string, label: string, value: string, onChange: (value: string) => void, disabled = false, required = false) =>
      <Field id={name} label={label} error={error(name)} required={required}>{control => <TextInput {...control} value={value} disabled={disabled} onChange={event => onChange(event.target.value)} />}</Field>,
    number: (name: string, label: string, value: number | null, onChange: (value: number | null) => void, disabled = false) =>
      <Field id={name} label={label} error={error(name)}>{control => <TextInput {...control} type="number" step="any" value={value ?? ''} disabled={disabled} onChange={event => onChange(event.target.validity.badInput ? Number.NaN : event.target.value === '' ? null : Number(event.target.value))} />}</Field>,
    port: (name: string, label: string, value: number | null, draft: string | undefined, onChange: (value: number | null) => void, onDraft: (draft?: string) => void, disabled = false) =>
      <Field id={name} label={label} error={error(name)}>{control => <TextInput {...control} type="text" inputMode="numeric" value={draft ?? (value == null ? '' : String(value))} disabled={disabled}
        onChange={event => { const next = event.target.value; onDraft(next === '' ? undefined : next); onChange(next === '' || /^\d+$/.test(next) ? next === '' ? null : Number(next) : null) }} />}</Field>,
    check: (label: string, value: boolean, onChange: (value: boolean) => void, disabled = false) =>
      <CheckField label={tx(label)} checked={value} disabled={disabled} onChange={event => onChange(event.target.checked)} />,
    select: (name: string, label: string, value: string, options: readonly (readonly [string, string])[], onChange: (value: string) => void, required = false) =>
      <Field id={name} label={label} error={error(name)} required={required}>{control => <Select {...control} value={value} onChange={event => onChange(event.target.value)}>{options.map(([key, text]) => <option key={key} value={key}>{text}</option>)}</Select>}</Field>,
  }
}
