import { tx, useLanguage } from '@/lib/i18n'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge } from '@/components/ui/status-badge'
import { levelVariant } from '@/features/artifacts/level-variant'
import { capabilityLabel, connectionHealth, secretStatusLabel, platformLockState, testMessage } from './labels'
import type { ConnectionTest, ConnectionView } from './types'
import { formatDateTime } from '@/lib/format'

export function HealthBadge({ connection }: { connection: Parameters<typeof connectionHealth>[0] }) {
  useLanguage()
  const health = connectionHealth(connection)
  return <StatusBadge variant={levelVariant[health.level]}>{health.label}</StatusBadge>
}

/** Space running out in everyday words; nothing for a healthy or unmeasured destination. */
export function CapacityPill({ status }: { status: string | undefined }) {
  useLanguage()
  if (status === 'Critical') return <StatusBadge variant="error">{tx("Alan dolmak üzere")}</StatusBadge>
  if (status === 'Warning') return <StatusBadge variant="warning">{tx("Alan azalıyor")}</StatusBadge>
  return null
}

export function ConnectionState({ connection }: { connection: Pick<ConnectionView, 'enabled' | 'effectiveEnabled' | 'administrativelyDisabled'> }) {
  useLanguage()
  return <div className="space-y-1">
    <StatusBadge status={connection.effectiveEnabled ? 'Active' : 'Disabled'} />
    <span className="block text-xs text-muted-foreground">{tx("Sahip tercihi:")}{' '}{connection.enabled ? tx('Etkin') : tx('Devre dışı')}</span>
    {connection.administrativelyDisabled && <>
      <StatusBadge variant="warning">{tx("Platform kilidi")}</StatusBadge>
      <span className="block text-xs text-muted-foreground">{tx(platformLockState)}</span>
    </>}
  </div>
}

export function CapabilityChips({ capabilities, label = tx('Yetenekler') }: { capabilities: readonly string[]; label?: string }) {
  useLanguage()
  if (capabilities.length === 0) return <span className="text-xs text-muted-foreground">{tx("Bildirilen yetenek yok")}</span>
  return <ul aria-label={label} className="flex flex-wrap gap-x-1 text-sm text-muted-foreground">
    {capabilities.map((capability, index) => <li key={capability}><span title={capability}>{capabilityLabel(capability)}</span>{index < capabilities.length - 1 && <span aria-hidden="true"> ·</span>}</li>)}
  </ul>
}

/** The result exactly as the backend reported it: NotTestable is a warning, never success, and the message is shown as returned. */
export function LastTest({ test }: { test: ConnectionTest | null }) {
  useLanguage()
  if (!test) return <span className="text-muted-foreground">{tx("Henüz test edilmedi")}</span>
  return <div className="space-y-0.5">
    <div className="flex flex-wrap items-center gap-1.5"><StatusBadge domain="connectionTest" status={String(test.status)} /><span className="text-xs text-muted-foreground"><RelativeTime value={test.testedAt} /></span></div>
    {(test.code || test.message) && <p className="whitespace-normal break-words text-xs text-muted-foreground">{testMessage(test)}</p>}
  </div>
}

export function SecretStatus({ connection }: { connection: Pick<ConnectionView, 'hasSecret' | 'secretUpdatedAt' | 'providerType' | 'configuration'> }) {
  useLanguage()
  if (connection.providerType === 'google-drive') {
    const reauth = connection.configuration?.reauthorizationRequired === 'true'
    const pending = reauth || !connection.hasSecret
    return <span className="inline-flex flex-wrap items-center gap-1.5">
      <StatusBadge variant={pending ? 'warning' : 'success'}>{reauth ? tx('Yeniden yetkilendirme gerekli') : pending ? tx('Yetkilendirme gerekiyor') : tx('Bağlı')}</StatusBadge>
      {connection.configuration?.accountEmail && <span className="text-xs text-muted-foreground">{String(connection.configuration.accountEmail)}</span>}
    </span>
  }
  return <span className="inline-flex flex-wrap items-center gap-1.5">
    <StatusBadge variant={connection.hasSecret ? 'success' : 'neutral'}>{secretStatusLabel(connection)}</StatusBadge>
    {connection.hasSecret && connection.secretUpdatedAt && <span className="text-xs text-muted-foreground">{formatDateTime(connection.secretUpdatedAt, tx('Henüz bildirilmedi'))}</span>}
  </span>
}
