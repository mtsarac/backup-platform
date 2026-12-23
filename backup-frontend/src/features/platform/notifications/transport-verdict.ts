import { tx } from '@/lib/i18n'

export function transportVerdict(transport: { configured: boolean; enabled: boolean }, channel: string) {
  if (transport.configured && transport.enabled) return { level: 'safe', label: tx('Çalışıyor'), sentence: tx("{0} bildirimleri gönderiliyor.", { "0": channel }) } as const
  if (transport.configured) return { level: 'attention', label: tx('Kapalı'), sentence: tx("{0} ayarları tamam ama aktarım kapalı; bildirim gönderilmiyor.", { "0": channel }) } as const
  if (transport.enabled) return { level: 'urgent', label: tx('Ayarlar eksik'), sentence: tx("{0} aktarımı açık ama ayarlar eksik; bildirim gönderilemiyor.", { "0": channel }) } as const
  return { level: 'neutral', label: tx('Kurulmadı'), sentence: tx("{0} henüz kurulmadı; bu yoldan bildirim gönderilemez.", { "0": channel }) } as const
}
