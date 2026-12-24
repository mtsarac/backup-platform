import { tx } from '@/lib/i18n'

export function transportVerdict(transport: { configured: boolean; enabled: boolean }) {
  if (transport.configured && transport.enabled) return { level: 'safe', label: tx('Çalışıyor') } as const
  if (transport.configured) return { level: 'attention', label: tx('Kapalı') } as const
  if (transport.enabled) return { level: 'urgent', label: tx('Ayarlar eksik') } as const
  return { level: 'neutral', label: tx('Kurulmadı') } as const
}
