import { tx } from '@/lib/i18n'
import { formatDay } from '@/lib/format'
import { CalendarMonth } from '@/components/ui/calendar-month'
import { dayValue } from '@/components/ui/calendar-day'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { TextInput } from '@/components/ui/text-input'
import { RadioField } from '@/components/ui/radio-field'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { WizardFooter } from '@/components/ui/wizard-footer'
import { chainReasonText } from './chain-reason-messages'
import { dayRangesFromResolution, emptyResolution, formatInstant, markedDays, parseTimeInput, wallClock, zoneOffsetLabel, type LocalCandidate } from './chain-moment'
import type { RestorePointResolution } from './types'

export interface ChainMomentStepProps {
  timeZone: string
  resolution: RestorePointResolution | undefined
  dayResolution?: RestorePointResolution | null
  targetResolution: RestorePointResolution['target'] | undefined
  latestAt: string | null
  choice: 'latest' | 'specific' | null
  day: string
  time: string
  candidates: LocalCandidate[]
  selectedCandidateUtc: string | null
  pending: boolean
  onChoice: (choice: 'latest' | 'specific') => void
  onDay: (day: string) => void
  onTime: (time: string) => void
  onCandidate: (utc: string) => void
  onSelectInstant: (utc: string) => void
  onBack: () => void
  month?: string; onMonthChange?: (month: string) => void; monthLoading?: boolean; minMonth?: string; maxMonth?: string
  onContinue: () => void
}

function displayTime(value: string): string {
  return value.endsWith(':00') ? value.slice(0, 5) : value
}

function zoneTime(instant: string, timeZone: string): string {
  const clock = wallClock(instant, timeZone)
  return `${formatDay(clock.day)} ${displayTime(clock.time)}`
}

export function ChainMomentStep({ timeZone, resolution, dayResolution, targetResolution, latestAt, choice, day, time, candidates, selectedCandidateUtc, pending, onChoice, onDay, onTime, onCandidate, onSelectInstant, onBack, onContinue, month, onMonthChange, monthLoading, minMonth, maxMonth }: ChainMomentStepProps) {
  const data = resolution ?? emptyResolution
  const { ranges, gaps } = dayRangesFromResolution(dayResolution ?? data, day, timeZone)
  const marked = markedDays(data, timeZone)
  const monthHasNoPoints = !monthLoading && resolution !== undefined && marked.size === 0
  const parsed = parseTimeInput(time)
  const ambiguous = candidates.length > 1
  const activeCandidate = candidates.find((candidate) => candidate.utc === selectedCandidateUtc) ?? candidates[0]
  const covered = choice === 'latest' || targetResolution?.outcome === 'Covered'
  const validTime = choice !== null && (choice === 'latest' || (Boolean(day) && parsed !== null && candidates.length > 0 && Boolean(targetResolution) && covered))
  const canContinue = validTime && !pending
  const offsetReference = activeCandidate?.utc ?? latestAt ?? (day ? `${day}T12:00:00Z` : month ? `${month}-15T12:00:00Z` : null)
  const zoneLabel = activeCandidate?.label ?? (offsetReference ? zoneOffsetLabel(offsetReference, timeZone) : null)
  const gapReason = chainReasonText(targetResolution?.reason) ?? (targetResolution ? tx('Bu saatte geri yüklenebilir bir an yok.') : undefined)
  const zoneUnknown = targetResolution?.reason === 'source-time-zone-unknown'
  const before = targetResolution?.nearestBefore
  const after = targetResolution?.nearestAfter
  const hint = zoneLabel ? tx('Saat dilimi: {0}', { '0': `${timeZone} · ${zoneLabel}` }) : tx('Saat dilimi: {0}', { '0': timeZone })

  return <Section title={tx('Hangi ana?')}>
    <div className="space-y-4">
      <fieldset className="space-y-3">
        <legend className="sr-only">{tx('Geri yükleme anı')}</legend>
        <div className="grid gap-3 sm:grid-cols-2">
          <RadioField name="restoreMoment" label={<span className="space-y-0.5">
            <span className="block font-medium">{tx('En son hal')}</span>
            <span className="block text-sm text-muted-foreground">{latestAt ? formatInstant(latestAt, timeZone) : tx('Geri yüklenebilir an yok')}</span>
          </span>} checked={choice === 'latest'} onChange={() => onChoice('latest')} />
          <RadioField name="restoreMoment" label={<span className="block font-medium">{tx('Belirli bir an')}</span>}
            checked={choice === 'specific'} onChange={() => onChoice('specific')} />
        </div>
      </fieldset>


      {choice === 'specific' && <div className="grid items-start gap-6 lg:grid-cols-[18rem_minmax(0,1fr)]">
        <div className="space-y-2">
          <p className="text-sm font-medium">{tx('Gün seçin')}</p>
          <CalendarMonth label={tx('Geri yükleme noktaları olan günler')} value={day} markedDays={marked} allowedDays={marked} onDay={(picked) => onDay(dayValue(picked))} month={month} onMonthChange={onMonthChange} daysDisabled={monthLoading} minMonth={minMonth} maxMonth={maxMonth} />
          <p role={monthHasNoPoints ? 'status' : undefined} className="text-xs text-muted-foreground">
            {monthHasNoPoints ? tx('Bu ayda geri yükleme noktası yok.') : tx('Noktalı günlerde geri yükleme noktası vardır.')}
          </p>
        </div>

        <div className="space-y-4">
          {day ? <p className="text-sm font-medium">{formatDay(day)}</p> : <p className="text-sm text-muted-foreground">{tx('Önce geri yükleme noktası olan bir gün seçin.')}</p>}
          <div className="grid items-start gap-4 sm:grid-cols-[12rem_minmax(0,1fr)]">
            <Field id="chain-time" label={tx('Saat (sn dahil)')} hint={hint}
              error={day ? (parsed === null ? tx('Saati SS:DD:SS biçiminde yazın.') : candidates.length === 0 ? tx('Bu yerel saat bu saat diliminde yaşanmadı; başka bir saat seçin.') : undefined) : undefined}>
              {(control) => <TextInput {...control} value={time} disabled={!day} onChange={(event) => onTime(event.target.value)} inputMode="numeric" autoComplete="off" spellCheck={false} />}
            </Field>
            {day && <div className="space-y-2 text-sm">
              <p className="font-medium">{tx('Bu günün geri yüklenebilir aralıkları')}</p>
              {ranges.length === 0 ? <p className="text-muted-foreground">{tx('Bu günde geri yükleme noktası yok.')}</p> : <ul className="space-y-1">
                {ranges.map((range) => <li key={`${range.kind}:${range.start}:${range.end}`} className="text-foreground">
                  {range.kind === 'full-day' ? tx('Bütün gün, her an')
                    : range.kind === 'point' ? tx('Yalnızca {0}', { '0': displayTime(range.start) })
                    : tx('{0} ile {1} arası her an', { '0': displayTime(range.start), '1': range.end === 'gün sonu' ? tx('gün sonu') : displayTime(range.end) })}
                  {range.conservative && <span className="text-muted-foreground"> · {tx('Aralığın sonu yaklaşıktır')}</span>}
                </li>)}
              </ul>}
              {gaps.map((gap, index) => <p key={`${gap.from}:${gap.to}:${index}`} className="text-sm text-muted-foreground">
                {tx('{0} ile {1} arası geri yüklenemez: {2}', { '0': displayTime(gap.from), '1': gap.to === 'gün sonu' ? tx('gün sonu') : displayTime(gap.to), '2': chainReasonText(gap.reason) ?? tx('Bu aralıkta yedek yok.') })}
              </p>)}
            </div>}
          </div>

          {ambiguous && <Notice tone="warning" title={tx('Saat değişimi: bu saat iki kez yaşandı')}>
            <p>{tx('Aynı yerel saat için iki farklı geri yükleme anı var. Erken olan seçildi; devam etmeden önce hangisini istediğinizi onaylayın.')}</p>
            <div className="mt-2 flex flex-wrap gap-4">
              {candidates.map((candidate) => <RadioField key={candidate.utc} name="dstOffset" label={`${time} ${candidate.label}`}
                checked={activeCandidate?.utc === candidate.utc} onChange={() => onCandidate(candidate.utc)} />)}
            </div>
          </Notice>}

          {day && parsed !== null && candidates.length > 0 && targetResolution && targetResolution.outcome !== 'Covered' && <Notice tone="warning" title={tx('Seçilen an geri yüklenemez')}>
            <p>{gapReason}</p>
            {zoneUnknown ? <Button type="button" variant="outline" size="sm" onClick={() => onChoice('latest')}>
              {tx('En son hali seç')}
            </Button> : (before || after) && <div className="space-y-2">
              {before && <div className="space-y-1">
                {Date.parse(before.earliestAt) !== Date.parse(before.latestAt) && <p className="text-sm text-muted-foreground">{tx('Önceki en yakın aralık: {0} - {1}', { '0': zoneTime(before.earliestAt, timeZone), '1': zoneTime(before.latestAt, timeZone) })}</p>}
                <Button type="button" variant="outline" size="sm" onClick={() => onSelectInstant(before.latestAt)}>
                  {tx('Önceki en yakın an: {0}', { '0': zoneTime(before.latestAt, timeZone) })}
                </Button>
              </div>}
              {after && <div className="space-y-1">
                {Date.parse(after.earliestAt) !== Date.parse(after.latestAt) && <p className="text-sm text-muted-foreground">{tx('Sonraki en yakın aralık: {0} - {1}', { '0': zoneTime(after.earliestAt, timeZone), '1': zoneTime(after.latestAt, timeZone) })}</p>}
                <Button type="button" variant="outline" size="sm" onClick={() => onSelectInstant(after.earliestAt)}>
                  {tx('Sonraki en yakın an: {0}', { '0': zoneTime(after.earliestAt, timeZone) })}
                </Button>
              </div>}
            </div>}
          </Notice>}
        </div>
      </div>}

      <WizardFooter back={<Button type="button" variant="outline" onClick={onBack}>{tx('← Geri')}</Button>}>
        <Button type="button" disabled={!canContinue} onClick={onContinue}>{tx('Devam et →')}</Button>
      </WizardFooter>
    </div>
  </Section>
}
