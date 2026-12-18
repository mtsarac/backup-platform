import { useId, useState } from 'react'
import { Clock } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Field } from '@/components/ui/field'
import { Select, TextInput } from '@/components/ui/text-input'
import { Switch } from '@/components/ui/switch'
import { FormGrid, PresetChoice, Question } from '@/features/backup-jobs/job-form-fields'
import { keepForLabel, retentionPresets } from '@/features/backup-jobs/job-wizard-model'
import { hourlyIntervals, nextRun, readSchedule, weekDays, writeSchedule, type ScheduleModel } from '@/features/backup-jobs/schedule-model'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { formatDateTimeInZone } from '@/lib/format'

type Props = { form: JobFormState; headingLevel?: 2 | 3 }

const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/

function TimeField({ label, value, onChange, disabled }: { label: string; value: string; onChange: (value: string) => void; disabled: boolean }) {
  const [draft, setDraft] = useState<string | null>(null)
  const text = draft ?? value
  return <Field label={label}>
    {control => <div className="relative">
      <Clock aria-hidden className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground" />
      <TextInput {...control} inputMode="numeric" placeholder="02:00" maxLength={5} className="pl-9" disabled={disabled} value={text} onChange={event => {
        const next = event.target.value
        if (timePattern.test(next)) { setDraft(null); onChange(next) } else setDraft(next)
      }} onBlur={() => setDraft(null)} />
    </div>}
  </Field>
}

export function ScheduleQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const { values, saved, set, errors } = form
  const { scheduled, schedule } = values
  const model = values.scheduleDraft ?? readSchedule(schedule.cronExpression)
  const typeId = useId()
  const titleId = useId()
  const switchId = useId()
  const time = model.kind === 'custom' ? '' : model.time
  const days = model.kind === 'daily' ? [...weekDays] : model.kind === 'days' ? model.days : []
  const dayLabels = [tx('Pzt'), tx('Sal'), tx('Çar'), tx('Per'), tx('Cum'), tx('Cmt'), tx('Paz')]
  const update = (next: ScheduleModel) => {
    const cron = writeSchedule(next)
    set({ scheduleDraft: next, ...(cron ? { schedule: { ...schedule, cronExpression: cron } } : {}) })
  }
  const description = !scheduled ? tx('Kapalıyken iş yalnızca elle çalıştırılır.')
    : model.kind === 'daily' ? tx('Her gün aynı saatte çalışır.')
    : model.kind === 'days' ? tx('Seçilen günlerde aynı saatte çalışır.')
    : model.kind === 'hourly' ? tx('Belirli aralıklarla gün boyunca çalışır.')
    : tx('Mevcut özel zamanlama olduğu gibi korunur.')
  const savedNext = form.job?.schedule?.nextOccurrenceAt ?? form.job?.nextOccurrenceAt
  const unchanged = schedule.cronExpression === saved.schedule.cronExpression && schedule.timeZone === saved.schedule.timeZone
  const [now] = useState(() => new Date())
  const next = !scheduled ? null : unchanged && savedNext ? new Date(savedNext) : nextRun(schedule.cronExpression, schedule.timeZone, now)
  const Heading = headingLevel === 2 ? 'h2' : 'h3'
  return <Card as="section" aria-labelledby={titleId} padding="lg">
    <div className="flex flex-col gap-3 xl:flex-row xl:items-start xl:justify-between">
      <div className="min-w-0 xl:flex-1">
        <Heading id={titleId} className="flex items-center gap-2 text-lg font-semibold text-foreground"><Clock aria-hidden className="size-4" />{tx('Yedek zamanlaması')}</Heading>
        <p className="mt-1 text-sm text-muted-foreground">{description}</p>
      </div>
      <div className="shrink-0">
        <label htmlFor={typeId} className="sr-only">{tx('Zamanlama türü')}</label>
        <Select id={typeId} disabled={!scheduled} value={model.kind} onChange={event => {
          const kind = event.target.value
          if (kind === 'custom') return
          const at = time || '02:00'
          if (kind === 'daily') update({ kind: 'daily', time: at })
          else if (kind === 'days') update({ kind: 'days', time: at, days: model.kind === 'days' ? model.days : [...weekDays] })
          else update({ kind: 'hourly', time: at, intervalHours: model.kind === 'hourly' ? model.intervalHours : 2 })
        }} className="h-8 w-auto rounded-full py-0 pr-8 pl-3 text-sm">
          <option value="daily">{tx('Her gün')}</option>
          <option value="days">{tx('Seçili günler')}</option>
          <option value="hourly">{tx('Saatlik aralık')}</option>
          {model.kind === 'custom' && <option value="custom">{tx('Özel zamanlama (mevcut)')}</option>}
        </Select>
      </div>
    </div>
    <div className="mt-5 space-y-5">
      {(model.kind === 'daily' || model.kind === 'days') && <div className="space-y-2">
        <div role="group" aria-label={tx('Günler')} className="flex flex-wrap gap-2">
          {weekDays.map((day, index) => <Button key={day} type="button" size="sm" className="rounded-full" variant={days.includes(day) ? 'default' : 'outline'} aria-pressed={days.includes(day)} disabled={!scheduled} onClick={() => {
            const nextDays = days.includes(day) ? days.filter(item => item !== day) : [...days, day].sort((a, b) => a - b)
            update({ kind: 'days', days: nextDays, time: time || '02:00' })
          }}>{dayLabels[index]}</Button>)}
        </div>
        {errors.scheduleDays && <p role="alert" className="text-sm text-destructive">{errors.scheduleDays}</p>}
      </div>}
      <div className="grid gap-4 sm:grid-cols-2">
        <TimeField label={model.kind === 'hourly' ? tx('Başlangıç saati') : tx('Saat')} value={time} disabled={!scheduled || model.kind === 'custom'} onChange={value => { if (model.kind !== 'custom') update({ ...model, time: value }) }} />
        {model.kind === 'hourly' && <Field label={tx('Aralık')}>{control => <Select {...control} disabled={!scheduled} value={String(model.intervalHours)} onChange={event => update({ ...model, intervalHours: Number(event.target.value) })}>
          {hourlyIntervals.map(hours => <option key={hours} value={hours}>{hours === 1 ? tx('Her saat') : tx('Her {0} saat', { '0': hours })}</option>)}
        </Select>}</Field>}
      </div>
      {scheduled && next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma: {0} ({1})', { '0': formatDateTimeInZone(next, schedule.timeZone), '1': schedule.timeZone })}</p>}
      {scheduled && model.kind === 'custom' && !next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma kaydedilmiş zamanlamadan okunur.')}</p>}
      <div className="flex items-start justify-between gap-4 border-t border-border pt-4">
        <div className="min-w-0">
          <label htmlFor={switchId} className="block text-sm font-medium text-foreground">{tx('Zamanlama etkin')}</label>
          <p id={`${switchId}-hint`} className="text-sm text-muted-foreground">{tx('Kapalıyken iş yalnızca elle çalıştırılır.')}</p>
        </div>
        <Switch id={switchId} checked={scheduled} aria-describedby={`${switchId}-hint`} onChange={event => set({ scheduled: event.target.checked })} className="mt-1" />
      </div>
    </div>
  </Card>
}

export function RetentionQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const { saved, values, set } = form
  const { retention } = values
  const customSaved = saved.retention.enabled && !retentionPresets.some(([seconds]) => seconds === saved.retention.keepForSeconds)
  const setRetention = (next: typeof retention) => set({ retention: next })
  return <Question compact={Boolean(form.job)} headingLevel={headingLevel} title={tx("Yedekler ne kadar süre saklansın?")} why={tx("Süresi dolan yedekler silinir; böylece depolama alanı gereksiz yere dolmaz.")}>
    <FormGrid>
      {form.job ? <Field label={tx("Saklama süresi")}>{control => <Select {...control} value={!retention.enabled ? 'off' : customSaved && retention.keepForSeconds === saved.retention.keepForSeconds ? 'custom' : String(retention.keepForSeconds)} onChange={event => {
        const value = event.target.value
        if (value === 'off') setRetention({ ...retention, enabled: false })
        else if (value === 'custom') setRetention(saved.retention)
        else setRetention({ ...retention, enabled: true, keepForSeconds: Number(value) })
      }}>
        {retentionPresets.map(([seconds]) => <option key={seconds} value={seconds}>{keepForLabel(seconds)}</option>)}
        <option value="off">{tx('Hiç silinmesin')}</option>
        {customSaved && <option value="custom">{tx('{0} (mevcut)', { '0': keepForLabel(saved.retention.keepForSeconds) })}</option>}
      </Select>}</Field> : <PresetChoice label={tx("Saklama süresi")} options={[
        ...retentionPresets.map(([seconds]) => ({ text: keepForLabel(seconds), pressed: retention.enabled && retention.keepForSeconds === seconds, onSelect: () => setRetention({ ...retention, enabled: true, keepForSeconds: seconds }) })),
        { text: tx('Hiç silinmesin'), pressed: !retention.enabled, onSelect: () => setRetention({ ...retention, enabled: false }) },
      ]} />}
      {form.job && JSON.stringify(retention) !== JSON.stringify(saved.retention) && <p className="text-sm text-muted-foreground md:col-span-2">{tx("Yeni süre yalnızca bundan sonraki yedeklere uygulanır; mevcut yedeklerin süresi değişmez.")}</p>}
    </FormGrid>
  </Question>
}

export function ScheduleStep(props: Props) {
  return <><ScheduleQuestion {...props} /><RetentionQuestion {...props} /></>
}
