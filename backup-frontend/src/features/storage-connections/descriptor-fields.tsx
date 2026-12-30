import { useId } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { CheckField } from '@/components/ui/check-field'
import { TextInput } from '@/components/ui/text-input'
import { SearchablePicker } from '@/components/ui/searchable-picker'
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
  if (providerType === 'ftp') {
    if (field.name === 'host') return tx("Sunucu adresi")
    if (field.name === 'port') return tx("Bağlantı noktası")
    if (field.name === 'folder') return tx("Yedeklerin saklanacağı klasör")
    if (field.name === 'encryption') return tx("Şifreleme")
    if (field.name === 'certificateFingerprint') return tx("Sunucu sertifikası parmak izi (SHA256) (isteğe bağlı)")
  }
  return tx(field.label)
}

export function ConfigFieldInputs({ fields, values, onChange, invalidName, providerType }: { fields: readonly ConfigField[]; values: FieldValues; onChange: (name: string, value: string | boolean) => void; invalidName?: string; providerType?: string }) {
  useLanguage()
  const prefix = useId()
  const visibleFields = editableConfigFields(providerType, fields)
    .filter((field) => !(providerType === 'ftp' && field.name === 'certificateFingerprint' && values.encryption !== 'ftps'))
  return <div className="flex flex-wrap gap-x-3 gap-y-5">{visibleFields.map((field) => {
    const id = `${prefix}-${field.name}`
    const invalid = invalidName === field.name
    const narrow = providerType === 'sftp' || providerType === 'ftp'
    const width = narrow && field.name === 'host' ? 'min-w-48 flex-1' : narrow && field.name === 'port' ? 'w-28' : 'w-full'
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
    if (providerType === 'ftp' && field.name === 'encryption') {
      return <div key={field.name} className={`space-y-1 text-sm ${width}`}>
        <SearchablePicker label={configLabel(field, providerType)} value={String(values[field.name] ?? 'ftps')} error={invalid ? tx('Geçerli bir şifreleme seçin.') : undefined}
          options={[{ value: 'ftps', label: tx("FTPS (TLS)") }, { value: 'none', label: tx("Düz FTP (şifresiz)") }]}
          onChange={(value) => onChange(field.name, value)} />
      </div>
    }
    return <div key={field.name} className={`space-y-1 text-sm ${width}`}>
      <label htmlFor={id} className={`block font-medium text-foreground${field.required ? ' required-mark' : ''}`}>{configLabel(field, providerType)}</label>
      <TextInput id={id} type={field.kind === 'Number' ? 'number' : 'text'} value={String(values[field.name] ?? '')} maxLength={field.kind === 'Text' ? field.maxLength ?? undefined : undefined}
        required={field.required} aria-invalid={invalid} onChange={(event) => onChange(field.name, event.target.value)} />
      {providerType === 'sftp' && field.name === 'hostKeyFingerprint' && <span className="block text-sm text-muted-foreground">{tx("Sunucu yöneticinizden parmak izini isteyin ya da ssh-keygen -lf çıktısını yapıştırın. Örnek: SHA256:AbCd…")}</span>}
      {providerType === 'ftp' && field.name === 'certificateFingerprint' && <span className="block text-sm text-muted-foreground">{tx("Sunucu güvenilir bir sertifika sunuyorsa boş bırakın. Kendinden imzalı sertifika için sunucu yöneticinizden SHA256 parmak izini isteyin. Örnek: SHA256:AbCd…")}</span>}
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
