import type { ConfigField, ConnectionConfiguration, ProviderDescriptor, SecretField, SecretValues, TenantCreateConnectionInput } from './types'

export type FieldValues = Record<string, string | boolean>

const hiddenConfigFields = new Set(['site', 'mediaClass'])
const googleDriveManagedFields = new Set(['accountEmail', 'accountName', 'folderId', 'reauthorizationRequired'])

export function editableConfigFields(providerType: string | undefined, fields: readonly ConfigField[]): ConfigField[] {
  return fields.filter((field) => !hiddenConfigFields.has(field.name) && !(providerType === 'sftp' && field.name === 'remoteBaseDirectory') && !(providerType === 'smb' && field.name === 'folder') && (providerType !== 'google-drive' || !googleDriveManagedFields.has(field.name)))
}

export function initialFieldValues(fields: readonly ConfigField[], configuration: ConnectionConfiguration = {}, providerType?: string): FieldValues {
  return Object.fromEntries(fields.map((field) => {
    const defaults = providerType === 'sftp' ? ({ port: '22', authenticationType: 'password' } as ConnectionConfiguration)
      : providerType === 'ftp' ? ({ port: '21', encryption: 'ftps' } as ConnectionConfiguration) : undefined
    const current = configuration[field.name] ?? defaults?.[field.name]
    if (field.kind === 'Boolean') return [field.name, current === 'true']
    return [field.name, current ?? '']
  }))
}

function typed(values: FieldValues, name: string) {
  const value = values[name]
  return typeof value === 'string' ? value.trim() : ''
}

export function buildConfiguration(fields: readonly ConfigField[], values: FieldValues, providerType?: string): ConnectionConfiguration {
  const configuration: ConnectionConfiguration = {}
  for (const field of fields) {
    if (field.kind === 'Boolean') configuration[field.name] = String(values[field.name] === true)
    else if (typed(values, field.name) !== '') configuration[field.name] = typed(values, field.name)
  }
  if (providerType === 'ftp' && values.encryption !== 'ftps') delete configuration.certificateFingerprint
  return configuration
}

export function configurationComplete(fields: readonly ConfigField[], values: FieldValues): boolean {
  return fields.every((field) => !field.required || field.kind === 'Boolean' || typed(values, field.name) !== '')
}

export function buildSecretValues(fields: readonly SecretField[], values: Record<string, string>): SecretValues {
  const secret: SecretValues = {}
  for (const field of fields) { const value = values[field.name]; if (value) secret[field.name] = value }
  return secret
}

export function secretsComplete(fields: readonly SecretField[], values: Record<string, string>): boolean {
  return fields.every((field) => !field.required || Boolean(values[field.name]))
}

export function activeSecretFields(providerType: string, configuration: FieldValues | ConnectionConfiguration, fields: readonly SecretField[]): SecretField[] {
  if (providerType === 'google-drive') return []
  if (providerType !== 'sftp') return [...fields]
  const keyAuthentication = configuration.authenticationType === 'private-key'
  return fields
    .filter((field) => keyAuthentication ? field.name === 'privateKey' || field.name === 'passphrase' : field.name === 'password')
    .map((field) => ({ ...field, required: field.name !== 'passphrase' }))
}

export function hasSecretInput(values: Record<string, string>): boolean {
  return Object.values(values).some(Boolean)
}
export function providerPayload(provider: ProviderDescriptor, name: string, config: FieldValues, secret: Record<string, string>): TenantCreateConnectionInput {
  const input: TenantCreateConnectionInput = { providerType: provider.providerType, name: name.trim() }
  if (provider.configFields.length > 0) input.configuration = buildConfiguration(provider.configFields, config, provider.providerType)
  const fields = activeSecretFields(provider.providerType, config, provider.secretFields)
  const credentials = buildSecretValues(fields, secret)
  if (hasSecretInput(credentials)) input.secret = credentials
  return input
}
