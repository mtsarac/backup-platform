import { useState, useId } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { CheckField } from '@/components/ui/check-field'
import { TextInput } from '@/components/ui/text-input'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { SecretField as SecretInput } from '@/components/ui/secret-field'
import { editableConfigFields, type FieldValues } from './descriptor-values'
import type { ConfigField, SecretField } from './types'

function configLabel(field: ConfigField, providerType?: string) {
  if (providerType === 'sftp') {
    if (field.name === 'authenticationType') return tx("Giriş yöntemi")
    if (field.name === 'remoteBaseDirectory') return tx("Yedeklerin saklanacağı klasör")
    if (field.name === 'hostKeyFingerprint') return tx("Sunucunun güvenlik parmak izi (SHA256)")
    if (field.name === 'host') return tx("Sunucu adresi")
  }
  return tx(field.label)

}
function RemoteFolderField({ id, label, value, onChange }: { id: string; label: string; value: string; onChange: (value: string) => void }) {
  useLanguage()
  const [editing, setEditing] = useState(false)
  const [name, setName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const current = value.replace(/^\/+/, '').split('/').filter(Boolean).at(-1) ?? ''
  function submit() {
    const trimmed = name.trim()
    if (!trimmed || trimmed === '.' || trimmed === '..' || /[\\/:*?"<>|\s]/.test(trimmed)) {
      setError(tx('Yalnızca klasör adı girin; yol ayırıcı karakter kullanılamaz.'))
      return
    }
    onChange(`/${trimmed}`)
    setEditing(false)
    setName('')
    setError(null)
  }
  return <div className="space-y-2 text-sm">
    <span id={`${id}-label`} className="block font-medium text-foreground">{label}</span>
    <div className="flex flex-wrap items-center gap-2">
      <span className="text-foreground">{current || tx('backup-platform')}</span>
      <Button type="button" variant="outline" size="sm" aria-expanded={editing} onClick={() => { setEditing(next => !next); setName(''); setError(null) }}>{tx('Değiştir')}</Button>
      {current && <Button type="button" variant="ghost" size="sm" onClick={() => { onChange(''); setEditing(false); setName(''); setError(null) }}>{tx('Varsayılan')}</Button>}
    </div>
    {editing && <div className="max-w-xs space-y-2">
      <Field label={tx('Klasör adı')} error={error ?? undefined} hint={tx('Yalnızca klasör adı girin; yol ayırıcı kullanılamaz.')}>
        {control => <TextInput {...control} maxLength={128} value={name} onChange={event => { setName(event.target.value); setError(null) }} onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); submit() } }} />}
      </Field>
      <Button type="button" size="sm" onClick={submit}>{tx('Klasörü kullan')}</Button>
    </div>}
  </div>
}

export function ConfigFieldInputs({ fields, values, onChange, invalidName, providerType }: { fields: readonly ConfigField[]; values: FieldValues; onChange: (name: string, value: string | boolean) => void; invalidName?: string; providerType?: string }) {
  useLanguage()
  const prefix = useId()
  const visibleFields = editableConfigFields(providerType, fields)
  return <div className="flex flex-wrap gap-x-3 gap-y-5">{visibleFields.map((field) => {
    const id = `${prefix}-${field.name}`
    const invalid = invalidName === field.name
    const width = providerType === 'sftp' && field.name === 'host' ? 'min-w-48 flex-1' : providerType === 'sftp' && field.name === 'port' ? 'w-28' : 'w-full'
    if ((providerType === 'sftp' && field.name === 'remoteBaseDirectory') || field.name === 'folderId') {
      return <div key={field.name} className={width}>
        <RemoteFolderField id={id} label={configLabel(field, providerType)} value={String(values[field.name] ?? '')} onChange={next => onChange(field.name, next)} />
      </div>
    }
    if (field.kind === 'Boolean') {
      return <CheckField key={field.name} className={width} id={id} label={configLabel(field, providerType)} checked={values[field.name] === true} aria-invalid={invalid} onChange={(event) => onChange(field.name, event.target.checked)} />
    }
    if (providerType === 'sftp' && field.name === 'authenticationType') {
      return <div key={field.name} className={`space-y-1 text-sm ${width}`}>
        <SearchablePicker label={configLabel(field, providerType)} value={String(values[field.name] ?? 'password')} error={invalid ? tx('Geçerli bir giriş yöntemi seçin.') : undefined}
          options={[{ value: 'password', label: tx("Parola") }, { value: 'private-key', label: tx("Özel anahtar") }]}
          onChange={(value) => onChange(field.name, value)} />
      </div>
    }
    return <div key={field.name} className={`space-y-1 text-sm ${width}`}>
      <label htmlFor={id} className={`block font-medium text-foreground${field.required ? ' required-mark' : ''}`}>{configLabel(field, providerType)}</label>
      <TextInput id={id} type={field.kind === 'Number' ? 'number' : 'text'} value={String(values[field.name] ?? '')} maxLength={field.kind === 'Text' ? field.maxLength ?? undefined : undefined}
        required={field.required} aria-invalid={invalid} onChange={(event) => onChange(field.name, event.target.value)} />
      {providerType === 'sftp' && field.name === 'hostKeyFingerprint' && <span className="block text-sm text-muted-foreground">{tx("Sunucu yöneticinizden parmak izini isteyin ya da ssh-keygen -lf çıktısını yapıştırın. Örnek: SHA256:AbCd…")}</span>}
    </div>
  })}</div>
}

export function SecretFieldInputs({ fields, values, onChange, invalidName, providerType, savedNames = [] }: { fields: readonly SecretField[]; values: Record<string, string>; onChange: (name: string, value: string) => void; invalidName?: string; providerType?: string; savedNames?: readonly string[] }) {
  useLanguage()
  const prefix = useId()
  return <>{fields.map((field) => <SecretInput key={field.name} id={`${prefix}-${field.name}`} label={tx(field.label)}
    multiline={providerType === 'sftp' && field.name === 'privateKey'} saved={savedNames.includes(field.name)} invalid={invalidName === field.name}
    hint={providerType === 'sftp' && field.name === 'passphrase' ? <span className="block">{tx("İsteğe bağlı; yalnızca şifreli özel anahtar için girin.")}</span> : undefined}
    required={field.required}
    value={values[field.name] ?? ''} onChange={(value) => onChange(field.name, value)} />)}</>
}
