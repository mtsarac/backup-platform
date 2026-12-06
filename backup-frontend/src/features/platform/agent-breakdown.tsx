import { tx, useLanguage } from '@/lib/i18n'
import type { AgentCounts } from './types'

const labels: [keyof AgentCounts, string, string][] = [
  ['online', 'Çevrimiçi', 'text-success'], ['offline', 'Çevrimdışı', 'text-foreground'], ['unknown', 'Bağlantı bilinmiyor', 'text-foreground'],
  ['disabled', 'Devre dışı', 'text-foreground'], ['revoked', 'İptal edilmiş', 'text-foreground'],
]

/** Connectivity and lifecycle counts as a row of plain figures. Each `dd` directly follows its `dt`. */
export function AgentBreakdown({ counts }: { counts: AgentCounts }) {
  useLanguage()
  return <dl className="grid grid-cols-2 gap-x-6 gap-y-4 sm:grid-cols-3 lg:grid-cols-6">
    <div className="border-l-2 border-border pl-3"><dt className="text-sm text-muted-foreground">{tx("Toplam")}</dt><dd className="text-xl font-semibold text-foreground">{counts.total}</dd></div>
    {labels.map(([key, label, tone]) => <div key={key} className="border-l-2 border-border pl-3"><dt className="text-sm text-muted-foreground">{tx(label)}</dt><dd className={`text-xl font-semibold ${tone}`}>{counts[key]}</dd></div>)}
  </dl>
}
