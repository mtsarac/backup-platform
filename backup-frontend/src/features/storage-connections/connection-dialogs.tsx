import { tx, useLanguage } from '@/lib/i18n'
import { TextInput } from '@/components/ui/text-input'
import { RequiredText } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { useEffect, useState } from 'react'
import { FormDialog } from '@/components/ui/form-dialog'
import { ConfigFieldInputs, SecretFieldInputs } from './descriptor-fields'
import { LocalTargetFields } from './local-target-fields'
import { activeSecretFields, buildConfiguration, buildSecretValues, configurationComplete, editableConfigFields, hasSecretInput, initialFieldValues, secretsComplete } from './descriptor-values'
import type { FieldValues } from './descriptor-values'
import type { ConnectionOps } from './hooks'
import { connectionDisplayName, errorField, invalidFieldName } from './labels'
import type { ConfigField, ConnectionView, PlatformUpdateConnectionInput, SecretField } from './types'

interface EditProps {
  connection: ConnectionView
  configFields: readonly ConfigField[]
  ops: ConnectionOps
  onClose: () => void
}

export function EditConnectionDialog({ connection, configFields, ops, onClose }: EditProps) {
  useLanguage()
  const { canEdit } = connection.permissions
  const editableFields = editableConfigFields(connection.providerType, configFields)
  const [name, setName] = useState(canEdit ? connection.name : connectionDisplayName(connection))
  const [values, setValues] = useState<FieldValues>(() => initialFieldValues(editableFields, connection.configuration, connection.providerType))
  const initialValues = initialFieldValues(editableFields, connection.configuration, connection.providerType)
  const mutation = ops.update

  const input: PlatformUpdateConnectionInput = {}
  if (canEdit && name.trim() !== connection.name) input.name = name.trim()
  if (canEdit && editableFields.length > 0 && editableFields.some((field) => values[field.name] !== initialValues[field.name])) {
    const editableNames = new Set(editableFields.map((field) => field.name))
    const preserved = Object.fromEntries(configFields.filter((field) => !editableNames.has(field.name) && Boolean(connection.configuration[field.name]?.trim())).map((field) => [field.name, connection.configuration[field.name]!.trim()]))
    input.configuration = { ...preserved, ...buildConfiguration(editableFields, values, connection.providerType) }
  }
  const valid = !canEdit || (name.trim() !== '' && configurationComplete(editableFields, values))

  return <FormDialog title={tx("Bağlantıyı düzenle: {0}", { "0": connectionDisplayName(connection) })} submitLabel={tx("Kaydet")} pendingLabel={tx("Kaydediliyor…")} pending={mutation.isPending}
    disabled={Object.keys(input).length === 0 || !valid} error={mutation.error} errorScope="storageConnection"
    onSubmit={() => mutation.mutate({ connection, input }, { onSuccess: onClose })} onClose={onClose}>
    <label className="block text-sm text-muted-foreground"><RequiredText>{tx("Ad")}</RequiredText><TextInput className="mt-1" value={name} required disabled={!canEdit} aria-invalid={errorField(mutation.error) === 'name'} onChange={(event) => setName(event.target.value)} />
    </label>
    {canEdit && editableFields.length > 0 && (connection.providerType === 'local'
      ? <LocalTargetFields config={values} onConfig={(field, value) => setValues((current) => ({ ...current, [field]: value }))} />
      : <ConfigFieldInputs providerType={connection.providerType} fields={editableFields} values={values} invalidName={invalidFieldName(mutation.error, 'configuration')} onChange={(field, value) => setValues((current) => ({ ...current, [field]: value }))} />)}
    {canEdit && connection.providerType === 'ftp' && values.encryption === 'none' && <Notice tone="warning">{tx("Düz FTP parola ve yedek verisini şifrelemeden gönderir. Sunucu destekliyorsa FTPS seçin.")}</Notice>}
    {canEdit && connection.providerType === 'sftp' && <p className="text-xs text-muted-foreground">{tx("Kimlik doğrulama yöntemini değiştirdikten sonra yeni yöntem için kimlik bilgisi ayarlayın ve bağlantıyı test edin. Kullanımdaki bir bağlantının sunucu, kullanıcı, dizin ve kimlik doğrulama yöntemi değiştirilemez.")}</p>}
  </FormDialog>
}

interface SecretProps {
  connection: ConnectionView
  fields: readonly SecretField[]
  ops: ConnectionOps
  onClose: () => void
}

export function SecretDialog({ connection, fields, ops, onClose }: SecretProps) {
  useLanguage()
  const [values, setValues] = useState<Record<string, string>>({})
  const activeFields = activeSecretFields(connection.providerType, connection.configuration, fields)
  const mutation = ops.setSecret
  const reset = mutation.reset
  useEffect(() => reset, [reset])

  function submit() {
    const secret = buildSecretValues(activeFields, values)
    setValues({})
    mutation.mutate({ connection, values: secret }, { onSuccess: () => { reset(); onClose() } })
  }

  return <FormDialog title={`${connection.hasSecret ? tx('Kimlik bilgisini yenile') : tx('Kimlik bilgisi ayarla')}: ${connectionDisplayName(connection)}`}
    description={tx("Değerler yalnızca sunucuya gönderilir; kaydedildikten sonra bir daha gösterilmez. Hata olursa alanları yeniden girmeniz gerekir.")}
    submitLabel={tx("Kaydet")} pendingLabel={tx("Kaydediliyor…")} pending={mutation.isPending}
    disabled={!hasSecretInput(buildSecretValues(activeFields, values)) || !secretsComplete(activeFields, values)} error={mutation.error} errorScope="storageConnection"
    onSubmit={submit} onClose={onClose}>
    {connection.providerType === 'sftp' && <p className="text-xs text-muted-foreground">{tx("Bu işlem kayıtlı kimlik bilgisinin tamamını değiştirir. Yeni")}{' '}{connection.configuration.authenticationType === 'private-key' ? tx('özel anahtarı ve gerekiyorsa parolasını') : tx('parolayı')}{' '}{tx("girin. Boş anahtar parolası eski parolayı korumaz.")}</p>}
    <SecretFieldInputs providerType={connection.providerType} fields={activeFields} savedNames={connection.secretFieldNames} values={values} invalidName={invalidFieldName(mutation.error, 'secret')} onChange={(field, value) => setValues((current) => ({ ...current, [field]: value }))} />
  </FormDialog>
}
