import { tx, useLanguage } from '@/lib/i18n'
import { formatDateTimeInZone } from '@/lib/format'
import { wallClock, zoneOffsetLabel } from './chain-moment'
import type { RestorePlanPartView } from './types'

const order = ['Full', 'Differential', 'TransactionLog'] as const

const summaryText: Record<string, { one: string; manyEn: string }> = {
  Full: { one: '{0} tam yedek ({1})', manyEn: '{0} full backups ({1})' },
  Differential: { one: '{0} fark yedeği ({1})', manyEn: '{0} differential backups ({1})' },
  TransactionLog: { one: '{0} işlem günlüğü yedeği ({1})', manyEn: '{0} transaction log backups ({1})' },
}

function zoneTimeOnly(instant: string, timeZone: string): string {
  return wallClock(instant, timeZone).time.slice(0, 5)
}

function groupSummary(parts: readonly RestorePlanPartView[], timeZone: string, language: string): string[] {
  return order.flatMap((type) => {
    const group = parts.filter((part) => part.backupType === type).sort((left, right) => Date.parse(left.at) - Date.parse(right.at))
    if (group.length === 0) return []
    const first = group[0]!
    const last = group.at(-1)!
    const times = group.length === 1 ? formatDateTimeInZone(first.at, timeZone)
      : wallClock(first.at, timeZone).day === wallClock(last.at, timeZone).day
        ? tx('{0} ile {1} arası', { '0': zoneTimeOnly(first.at, timeZone), '1': zoneTimeOnly(last.at, timeZone) })
        : tx('{0} ile {1} arası', { '0': formatDateTimeInZone(first.at, timeZone), '1': formatDateTimeInZone(last.at, timeZone) })
    const template = summaryText[type]!
    const key = group.length > 1 && language === 'en' ? template.manyEn : template.one
    return [tx(key, { '0': group.length, '1': times })]
  })
}

export function ChainPlanParts({ parts, timeZone }: { parts: readonly RestorePlanPartView[]; timeZone: string }) {
  const { language } = useLanguage()
  return <div className="space-y-2">
    <p className="text-sm font-medium">{tx('Kullanılacak yedekler')}</p>
    <p className="text-sm text-foreground">{groupSummary(parts, timeZone, language).join(', ')}</p>
    {parts.length > 0 && <p className="text-xs text-muted-foreground">
      {tx('Saat dilimi: {0}', { '0': [timeZone, zoneOffsetLabel(parts[0]!.at, timeZone)].filter(Boolean).join(' · ') })}
    </p>}
  </div>
}
