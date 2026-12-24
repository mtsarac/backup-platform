import { tx } from '@/lib/i18n'
import { formatBytes, formatDateOnly } from '@/lib/format'
import type { StatusLevel } from '@/lib/status'
import { platformPaths } from '../paths'
import type { PlatformSummary, SystemStatus, SystemStatusCertificate } from '../types'

export interface Attention { key: string; text: string; to: string; level: StatusLevel }

const certificateLabels: Record<string, () => string> = {
  valid: () => tx('Geçerli'),
  expiring: () => tx('Yakında doluyor'),
  expired: () => tx('Süresi doldu'),
  unreachable: () => tx('Ulaşılamadı'),
  unknown: () => tx('Bilinmiyor'),
  unusable: () => tx('Kullanılamıyor'),
}

export function certificateLabel(state: string) {
  return (certificateLabels[state] ?? certificateLabels.unknown!)()
}

export function certificateVariant(state: string): 'success' | 'warning' | 'error' | 'neutral' {
  if (state === 'valid') return 'success'
  if (state === 'expired' || state === 'unusable') return 'error'
  if (state === 'expiring' || state === 'unreachable') return 'warning'
  return 'neutral'
}

export const certificateSourceLabels: Record<string, string> = {
  get agent_mtls() { return tx('Bilgisayar sertifikaları (mTLS)') },
  get issuer() { return tx('Veren sertifika') },
  get public_https() { return tx('Genel HTTPS sertifikası') },
  get agent_credential() { return tx('Bilgisayar kimlik bilgisi gizli anahtarı') },
}

export function certificateExpiry(certificate: SystemStatusCertificate) {
  if (!certificate.expiresAt) return tx('Son kullanma: Bilinmiyor')
  const date = tx('Son kullanma: {0}', { '0': formatDateOnly(certificate.expiresAt, tx('Bilinmiyor')) })
  return certificate.daysRemaining !== null && certificate.daysRemaining >= 0
    ? `${date} · ${tx('{0} gün kaldı', { '0': certificate.daysRemaining })}`
    : date
}

export function summaryAttention(data: PlatformSummary): Attention[] {
  const items: Attention[] = []
  if (data.failedRunsLast24Hours > 0) items.push({ key: 'runs', text: tx("Son 24 saatte {0} yedekleme denemesi başarısız oldu.", { "0": data.failedRunsLast24Hours }), to: platformPaths.audit(), level: 'attention' })
  if (data.agents.offline > 0) items.push({ key: 'offline', text: tx("{0} yedekleme bilgisayarı çevrimdışı.", { "0": data.agents.offline }), to: `${platformPaths.agents()}?connectivity=offline`, level: 'attention' })
  if (data.agents.unknown > 0) items.push({ key: 'unknown', text: tx("{0} yedekleme bilgisayarının bağlantı durumu bilinmiyor.", { "0": data.agents.unknown }), to: `${platformPaths.agents()}?connectivity=unknown`, level: 'neutral' })
  if (data.agents.disabled > 0) items.push({ key: 'disabled', text: tx("{0} yedekleme bilgisayarı devre dışı bırakılmış.", { "0": data.agents.disabled }), to: `${platformPaths.agents()}?status=Disabled`, level: 'attention' })
  return items
}

export function snapshotAttention(status: SystemStatus): Attention[] {
  const items: Attention[] = []
  for (const area of status.areas) {
    if (area.state === 'Available') continue
    const used = area.capacity.usedBytes !== null ? formatBytes(area.capacity.usedBytes) : tx('Bilinmiyor')
    const total = area.capacity.totalBytes !== null ? formatBytes(area.capacity.totalBytes) : tx('Bilinmiyor')
    const text = area.capacity.available
      ? tx("{0} alanı: {1} / {2} kullanıldı", { '0': area.name, '1': used, '2': total })
      : tx('{0} depolama alanı kullanılamıyor', { '0': area.name })
    items.push({
      key: `area:${area.id}`,
      text: area.sharedVolume ? `${text} (${tx('paylaşılan disk')})` : text,
      to: platformPaths.storageAreas,
      level: area.state === 'Critical' || area.state === 'CapacityUnavailable' ? 'urgent' : 'attention',
    })
  }
  if (status.agents.silent > 0) items.push({
    key: 'silent',
    text: tx("{0} yedekleme bilgisayarı {1} dakikadır sessiz.", { '0': status.agents.silent, '1': status.agents.silentThresholdMinutes }),
    to: `${platformPaths.agents()}?connectivity=offline`,
    level: 'attention',
  })
  if (status.failedRunsLast24Hours > 0) items.push({
    key: 'runs',
    text: tx("Son 24 saatte {0} yedekleme denemesi başarısız oldu.", { "0": status.failedRunsLast24Hours }),
    to: platformPaths.audit(),
    level: 'attention',
  })
  for (const entry of status.certificates) {
    if (!['expiring', 'expired', 'unreachable', 'unusable'].includes(entry.state)) continue
    items.push({
      key: `certificate:${entry.source}`,
      text: tx('Sertifika ({0}): {1}', { '0': certificateLabel(entry.state), '1': entry.subject }),
      to: `${platformPaths.root}?tab=certificates`,
      level: entry.state === 'expired' ? 'urgent' : entry.state === 'unknown' ? 'neutral' : 'attention',
    })
  }
  if (status.alerts.length > 0) items.push({
    key: 'alerts',
    text: tx("{0} etkin uyarı koşulu var.", { '0': status.alerts.length }),
    to: platformPaths.notificationTransports,
    level: 'attention',
  })
  return items
}
export function attentionItems(data: PlatformSummary, status?: SystemStatus | null): Attention[] {
  const fromSummary = status ? summaryAttention(data).filter(item => item.key !== 'runs' || status.failedRunsLast24Hours === 0) : summaryAttention(data)
  return [...(status ? snapshotAttention(status) : []), ...fromSummary]
}
