import { tx } from '@/lib/i18n'

export function redactedEndpoint(endpoint: string | null) {
  if (!endpoint) return tx('Hedef ayarlanmadı')
  try {
    const url = new URL(endpoint)
    return `${url.origin}${url.pathname.length > 1 ? '/…' : ''}`
  } catch {
    return tx('Hedef gizlendi')
  }
}
