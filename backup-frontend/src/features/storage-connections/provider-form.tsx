import { tx, useLanguage } from '@/lib/i18n'
import { Notice } from '@/components/ui/notice'
import { ConfigFieldInputs, SecretFieldInputs } from './descriptor-fields'
import { activeSecretFields, editableConfigFields } from './descriptor-values'
import type { FieldValues } from './descriptor-values'
import { invalidFieldName } from './labels'
import type { ProviderDescriptor } from './types'

export function ProviderFields({ provider, config, secret, error, savedNames, onConfig, onSecret }: {
  provider: ProviderDescriptor; config: FieldValues; secret: Record<string, string>; error: unknown; savedNames?: readonly string[]
  onConfig: (name: string, value: string | boolean) => void; onSecret: (name: string, value: string) => void
}) {
  useLanguage()
  const configFields = editableConfigFields(provider.providerType, provider.configFields)
  const fields = activeSecretFields(provider.providerType, config, provider.secretFields)
    .map(field => savedNames?.includes(field.name) ? { ...field, required: false } : field)
  return <>
    {configFields.length > 0 && <ConfigFieldInputs providerType={provider.providerType} fields={configFields} values={config} invalidName={invalidFieldName(error, 'configuration')} onChange={onConfig} />}
    {provider.providerType === 'ftp' && config.encryption === 'none' && <Notice tone="warning">{tx('Düz FTP parola ve yedek verisini şifrelemeden gönderir. Sunucu destekliyorsa FTPS seçin.')}</Notice>}
    {fields.length > 0 && <div className="space-y-3">
      <p className="text-sm text-muted-foreground">{tx("Kimlik bilgisi değerleri yalnızca sunucuya gönderilir; kaydedildikten sonra bir daha gösterilmez.")}</p>
      <SecretFieldInputs providerType={provider.providerType} fields={fields} values={secret} savedNames={savedNames} invalidName={invalidFieldName(error, 'secret')} onChange={onSecret} />
    </div>}
  </>
}

