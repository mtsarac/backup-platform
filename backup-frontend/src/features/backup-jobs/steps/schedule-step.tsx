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
import { defaultSchedule, entryOf, withEntry, type PlanEntryValues } from '@/features/backup-jobs/job-form-values'
import { hourlyIntervals, nextRun, readSchedule, weekDays, writeSchedule, type ScheduleModel } from '@/features/backup-jobs/schedule-model'
import type { BackupType } from '@/features/backup-jobs/types'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { formatDateTimeInZone } from '@/lib/format'

type Props = { form: JobFormState; headingLevel?: 2 | 3 }

const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/

const typeLabels: Record<BackupType, string> = {
  Full: 'Tam yedek',
  Differential: 'Fark yedeği',
  TransactionLog: 'İşlem günlüğü yedeği',
}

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

function Segments<T extends string | number>({ label, value, options, disabled, onChange }: {
  label: string; value: T; options: readonly (readonly [T, string])[]; disabled?: boolean; onChange: (value: T) => void
}) {
  return <div role="group" aria-label={label} className="inline-flex flex-wrap gap-0.5 rounded-lg border border-border p-0.5">
    {options.map(([option, text]) => <Button key={option} type="button" size="sm" className="rounded-md" variant={value === option ? 'default' : 'ghost'} aria-pressed={value === option} disabled={disabled} onClick={() => onChange(option)}>{text}</Button>)}
  </div>
}

function ScheduleEntryEditor({ form, backupType, headingLevel }: Props & { backupType: BackupType }) {
  useLanguage()
  const { values, saved, set, errors } = form
  const titleId = useId()
  const switchId = useId()
  const [now] = useState(() => new Date())
  const entry = entryOf(values, backupType)
  if (!entry) return null
  const { schedule } = entry
  const model = entry.draft ?? readSchedule(schedule.cronExpression)
  const time = model.kind === 'custom' ? '' : model.time
  const days = model.kind === 'days' ? model.days : []
  const dayLabels = [tx('Pzt'), tx('Sal'), tx('Çar'), tx('Per'), tx('Cum'), tx('Cmt'), tx('Paz')]
  const apply = (change: (entry: PlanEntryValues) => Partial<PlanEntryValues>) =>
    set(current => ({ plan: withEntry(current, backupType, change(entryOf(current, backupType)!)).plan }))
  const update = (next: ScheduleModel) => {
    const cron = writeSchedule(next)
    apply(now => ({ draft: next, ...(cron ? { schedule: { ...now.schedule, cronExpression: cron } } : {}) }))
  }
  const savedEntry = entryOf(saved, backupType)
  const savedNext = savedEntry?.schedule.nextOccurrenceAt
  const unchanged = savedEntry !== undefined && schedule.cronExpression === savedEntry.schedule.cronExpression && schedule.timeZone === savedEntry.schedule.timeZone
  const valid = model.kind !== 'days' || model.days.length > 0
  const next = !schedule.enabled || !valid ? null : unchanged && savedNext ? new Date(savedNext) : nextRun(schedule.cronExpression, schedule.timeZone, now)
  const Heading = headingLevel === 2 ? 'h2' : 'h3'
  const daysError = errors[backupType === 'Full' ? 'scheduleDays' : `${backupType}.scheduleDays`]
  const description = !schedule.enabled ? tx('Kapalıyken bu yedek türü çalışmaz; kaydedilmiş değerler korunur.')
    : model.kind === 'daily' ? tx('Her gün aynı saatte çalışır.')
    : model.kind === 'days' ? tx('Seçilen günlerde aynı saatte çalışır.')
    : model.kind === 'hourly' ? tx('Belirli aralıklarla gün boyunca çalışır.')
    : tx('Mevcut özel zamanlama olduğu gibi korunur.')
  return <div className="space-y-4 border-t border-border pt-4 first:border-t-0 first:pt-0" aria-labelledby={titleId}>
    <div className="flex items-start justify-between gap-4">
      <div className="min-w-0">
        <Heading id={titleId} className="flex items-center gap-2 text-base font-semibold text-foreground"><Clock aria-hidden className="size-4" />{tx(typeLabels[backupType])}</Heading>
        <p className="mt-1 text-sm text-muted-foreground">{description}</p>
      </div>
      <Switch id={switchId} aria-label={tx('{0} zamanlaması etkin', { '0': tx(typeLabels[backupType]) })} checked={schedule.enabled} onChange={event => apply(now => ({ schedule: { ...now.schedule, enabled: event.target.checked } }))} className="mt-1" />
    </div>
    <div>
      <Segments<ScheduleModel['kind']> label={tx('Zamanlama türü')} value={model.kind} disabled={!schedule.enabled} options={[['daily', tx('Her gün')], ['days', tx('Seçili günler')], ['hourly', tx('Saat aralığıyla')]]} onChange={kind => {
        const at = time || '02:00'
        if (kind === 'daily') update({ kind: 'daily', time: at })
        else if (kind === 'days') update({ kind: 'days', time: at, days: model.kind === 'days' ? model.days : [...weekDays] })
        else if (kind === 'hourly') update({ kind: 'hourly', time: at, intervalHours: model.kind === 'hourly' ? model.intervalHours : 2 })
      }} />
    </div>
    <div className="space-y-5">
      {model.kind === 'days' && <div className="space-y-2">
        <div role="group" aria-label={tx('Günler')} className="flex flex-wrap gap-2">
          {weekDays.map((day, index) => <Button key={day} type="button" size="sm" className="rounded-full" variant={days.includes(day) ? 'default' : 'outline'} aria-pressed={days.includes(day)} disabled={!schedule.enabled} onClick={() => apply(now => {
            const currentModel = now.draft ?? readSchedule(now.schedule.cronExpression)
            const currentDays = currentModel.kind === 'days' ? currentModel.days : [...weekDays]
            const nextDays = currentDays.includes(day) ? currentDays.filter(item => item !== day) : [...currentDays, day].sort((a, b) => a - b)
            const next: ScheduleModel = { kind: 'days', days: nextDays, time: currentModel.kind === 'custom' ? '02:00' : currentModel.time }
            const cron = writeSchedule(next)
            return { draft: next, ...(cron ? { schedule: { ...now.schedule, cronExpression: cron } } : {}) }
          })}>{dayLabels[index]}</Button>)}
        </div>
        {daysError && <p role="alert" className="text-sm text-destructive">{daysError}</p>}
      </div>}
      <div className="space-y-4">
        <div className="max-w-xs"><TimeField label={model.kind === 'hourly' ? tx('Başlangıç saati') : tx('Saat')} value={time} disabled={!schedule.enabled || model.kind === 'custom'} onChange={value => { if (model.kind !== 'custom') update({ ...model, time: value }) }} /></div>
        {model.kind === 'hourly' && <div className="space-y-2">
          <p className="text-sm font-medium text-foreground">{tx('Aralık')}</p>
          <Segments<number> label={tx('Aralık')} value={model.intervalHours} disabled={!schedule.enabled} options={hourlyIntervals.map(hours => [hours, hours === 1 ? tx('Her saat') : tx('Her {0} saat', { '0': hours })] as const)} onChange={hours => update({ ...model, intervalHours: hours })} />
        </div>}
      </div>
      {schedule.enabled && next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma: {0} ({1})', { '0': formatDateTimeInZone(next, schedule.timeZone), '1': schedule.timeZone })}</p>}
      {schedule.enabled && model.kind === 'custom' && !next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma kaydedilmiş zamanlamadan okunur.')}</p>}
    </div>
  </div>
}

export function ScheduleQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const titleId = useId()
  const { values, set } = form
  const canType = values.configuration.engine === 'mssql'
  const fullZone = entryOf(values, 'Full')?.schedule.timeZone ?? 'UTC'
  const Heading = headingLevel === 2 ? 'h2' : 'h3'
  const add = (backupType: BackupType) => set(current => ({ plan: [...current.plan, { backupType, schedule: defaultSchedule(backupType, fullZone), draft: null }] }))
  return <Card as="section" aria-labelledby={titleId} padding="lg">
    <Heading id={titleId} className="flex items-center gap-2 text-lg font-semibold text-foreground"><Clock aria-hidden className="size-4" />{tx('Yedek zamanlaması')}</Heading>
    <p className="mt-1 text-sm text-muted-foreground">{tx('Her yedek türünün kendi zamanlaması vardır. Tam yedek zorunludur; fark ve işlem günlüğü yedekleri isteğe bağlıdır.')}</p>
    <div className="mt-5 space-y-6">
      <ScheduleEntryEditor form={form} backupType="Full" headingLevel={headingLevel} />
      {canType && ['Differential', 'TransactionLog'].map(type => {
        const backupType = type as BackupType
        const entry = entryOf(values, backupType)
        return entry
          ? <ScheduleEntryEditor key={backupType} form={form} backupType={backupType} headingLevel={headingLevel} />
          : <Button key={backupType} type="button" variant="outline" onClick={() => add(backupType)}>{tx('{0} zamanlaması ekle', { '0': tx(typeLabels[backupType]) })}</Button>
      })}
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
