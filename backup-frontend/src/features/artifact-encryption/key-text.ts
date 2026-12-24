import { formatDateTime } from '@/lib/format'
import { tx } from '@/lib/i18n'
import type { TenantEncryption, WrapKey } from './types'

export function keyLabel(key: WrapKey) {
  return key.state === 'Active' ? tx('Etkin anahtar') : key.state === 'Retired' ? tx('Kullanımdan kaldırılmış anahtar') : tx('Önceki anahtar')
}

export function recoveryKeyDetails({ platformRecovery, tenantRecovery }: TenantEncryption, platformView = false) {
  return [
    ...(platformRecovery.keyId ? [
      { label: tx('Platform kurtarma anahtarı kimliği'), value: platformRecovery.keyId },
      { label: tx('Platform kurtarma anahtarı sürümü'), value: String(platformRecovery.keyVersion) },
    ] : []),
    ...(tenantRecovery ? [
      { label: platformView ? tx('Kurtarma anahtarı kimliği') : tx('Kurtarma anahtarınızın kimliği'), value: tenantRecovery.keyId },
      { label: platformView ? tx('Kurtarma anahtarı sürümü') : tx('Kurtarma anahtarınızın sürümü'), value: String(tenantRecovery.keyVersion) },
      { label: tx('Kurtarma anahtarının eklenme zamanı'), value: formatDateTime(tenantRecovery.createdAt) },
    ] : []),
  ]
}
