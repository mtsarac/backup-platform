import { useId, useState } from 'react'
import { Clock } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { SettingRow, SettingRows } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { Select, TextInput } from '@/components/ui/text-input'
import { Switch } from '@/components/ui/switch'
import { FormGrid, PresetChoice, Question } from '@/features/backup-jobs/job-form-fields'
import { keepForLabel, retentionPresets, schedulePresetLabel } from '@/features/backup-jobs/job-wizard-model'
import { defaultSchedule, entryOf, isChainPlan, withEntry, type PlanEntryValues } from '@/features/backup-jobs/job-form-values'
import { hourlyIntervals, minuteIntervals, nextRun, readSchedule, weekDays, writeSchedule, type ScheduleModel } from '@/features/backup-jobs/schedule-model'
import type { BackupType } from '@/features/backup-jobs/types'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { useOpenRow } from '@/hooks/use-open-row'
import { actionName } from '@/lib/accessible-name'
import { formatDateTime } from '@/lib/format'
import { statusLabel } from '@/lib/status'
import { ProtectionStep } from './protection-step'

type Props = { form: JobFormState; headingLevel?: 2 | 3 }
export type SchedulePart = 'types' | 'schedules' | 'protection'

const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/
const zoneOptions = ['UTC', 'Europe/Istanbul', 'Europe/London', 'Europe/Berlin', 'America/New_York', 'America/Los_Angeles', 'Asia/Tokyo'] as const
const partLabels = { types: 'Yedek türleri', schedules: 'Zamanlamalar', protection: 'Saklama ve koruma' } as const
const typeDescriptions: Record<BackupType, string> = {
  get Full() { return tx('Veritabanının tamamını alır; diğer yedeklerin temelidir.') },
  get Differential() { return tx('Fark yedeği tam yedekten küçüktür ve daha hızlı alınır.') },
  get TransactionLog() { return tx('İşlem günlüğündeki değişiklikleri alır; kesintisiz geri yüklemeyi sağlar.') },
}
const switchDescriptions: Record<BackupType, string> = {
  get Full() { return tx('Kapalıysa bu yedek türü yalnızca elle başlatılır.') },
  get Differential() { return tx('Kapalıysa bu yedek türü alınmaz.') },
  get TransactionLog() { return tx('Kapalıysa bu yedek türü alınmaz.') },
}

const displayZone = (values: JobFormState['values']) => entryOf(values, 'Full')?.schedule.timeZone ?? 'UTC'
const zoneList = (current: string) => [...new Set([current, ...zoneOptions, Intl.DateTimeFormat().resolvedOptions().timeZone])]

function nextOf(entry: PlanEntryValues, saved: JobFormState['saved'], now: Date): Date | null {
  const { schedule } = entry
  const model = entry.draft ?? readSchedule(schedule.cronExpression)
  if (!schedule.enabled || model.kind === 'days' && model.days.length === 0) return null
  const savedEntry = entryOf(saved, entry.backupType)
  const unchanged = savedEntry !== undefined && schedule.cronExpression === savedEntry.schedule.cronExpression && schedule.timeZone === savedEntry.schedule.timeZone
  return unchanged && savedEntry?.schedule.nextOccurrenceAt ? new Date(savedEntry.schedule.nextOccurrenceAt) : nextRun(schedule.cronExpression, schedule.timeZone, now)
}

function useBackupTypeToggle(form: JobFormState) {
  const { values, set } = form
  const [pending, setPending] = useState<BackupType | null>(null)
  const setEnabled = (current: JobFormState['values'], backupType: BackupType, enabled: boolean) => ({
    plan: entryOf(current, backupType)
      ? withEntry(current, backupType, { schedule: { ...entryOf(current, backupType)!.schedule, enabled } }).plan
      : [...current.plan, { backupType, schedule: defaultSchedule(backupType, displayZone(current)), draft: null }],
  })
  const enableFullPlan = (plan: PlanEntryValues[]) => plan.map(entry => entry.backupType === 'Full' ? { ...entry, schedule: { ...entry.schedule, enabled: true } } : entry)
  const toggle = (backupType: BackupType, enabled: boolean) => {
    if (backupType === 'Full') {
      if (!enabled && isChainPlan(values.plan)) return
      set(current => setEnabled(current, backupType, enabled))
      return
    }
    if (!enabled || !values.configuration.copyOnly) set(current => {
      const next = setEnabled(current, backupType, enabled)
      return enabled ? { ...next, plan: enableFullPlan(next.plan) } : next
    })
    else setPending(backupType)
  }
  const confirm = () => {
    if (!pending) return
    const backupType = pending
    setPending(null)
    set(current => {
      const next = setEnabled(current, backupType, true)
      return { ...next, configuration: { ...current.configuration, copyOnly: false }, confirmAnchor: true, plan: enableFullPlan(next.plan) }
    })
  }
  return { pending, close: () => setPending(null), toggle, confirm }
}

function CopyOnlyConfirm({ open, onClose, onConfirm }: { open: boolean; onClose: () => void; onConfirm: () => void }) {
  useLanguage()
  return <ConfirmDialog open={open} onClose={onClose} pending={false} destructive={false}
    title={tx('Bağımsız kopya (copy-only) kapatılsın mı?')}
    consequence={{ what: tx('Sıradaki tam yedek, sonraki fark ve işlem günlüğü yedeklerinin temeli olur.'), who: tx('Bu işin koruduğu veritabanının yedekleri ve geri yükleme noktaları etkilenir.'), reversible: tx('Copy-only yeniden açılabilir; ancak zincir başladıktan sonra fark ve işlem günlüğü yedeklerini kapatmanız gerekir.') }}
    confirmLabel={tx('Bağımsız kopyayı kapat ve devam et')} onConfirm={onConfirm} />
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

function ScheduleEntryEditor({ form, backupType, headingLevel, now, onToggle }: Props & { backupType: BackupType; headingLevel?: 2 | 3; now: Date; onToggle: (enabled: boolean) => void }) {
  useLanguage()
  const { values, saved, set, errors } = form
  const titleId = useId()
  const switchId = useId()
  const lockId = useId()
  const entry = entryOf(values, backupType)
  if (!entry) return null
  const { schedule } = entry
  const locked = backupType === 'Full' && schedule.enabled && isChainPlan(values.plan)
  const model = entry.draft ?? readSchedule(schedule.cronExpression)
  const time = model.kind === 'custom' || model.kind === 'minutes' ? '' : model.time
  const days = model.kind === 'days' ? model.days : []
  const dayLabels = [tx('Pzt'), tx('Sal'), tx('Çar'), tx('Per'), tx('Cum'), tx('Cmt'), tx('Paz')]
  const apply = (change: (entry: PlanEntryValues) => Partial<PlanEntryValues>) =>
    set(current => ({ plan: withEntry(current, backupType, change(entryOf(current, backupType)!)).plan }))
  const update = (next: ScheduleModel) => {
    const cron = writeSchedule(next)
    apply(current => ({ draft: next, ...(cron ? { schedule: { ...current.schedule, cronExpression: cron } } : {}) }))
  }
  const next = nextOf(entry, saved, now)
  const Heading = form.job ? 'p' : headingLevel === 2 ? 'h2' : 'h3'
  const daysError = errors[backupType === 'Full' ? 'scheduleDays' : `${backupType}.scheduleDays`]
  const graceError = errors[backupType === 'Full' ? 'missedRunGraceSeconds' : `${backupType}.missedRunGraceSeconds`]
  const kinds: readonly (readonly [ScheduleModel['kind'], string])[] = [
    ['daily', tx('Her gün')], ['days', tx('Seçili günler')], ['hourly', tx('Saat aralığıyla')],
    ...(backupType === 'TransactionLog' ? [['minutes', tx('Dakika aralığıyla')] as const] : []),
  ]
  return <div className="space-y-3" aria-labelledby={titleId}>
    <div className="space-y-1">
      <Heading id={titleId} className="flex items-center gap-2 text-base font-semibold text-foreground"><Clock aria-hidden className="size-4" />{statusLabel('backupType', backupType)}</Heading>
      <p className="text-sm text-muted-foreground">{typeDescriptions[backupType]}</p>
    </div>
    <Segments<ScheduleModel['kind']> label={tx('Zamanlama türü')} value={model.kind} disabled={!schedule.enabled} options={kinds} onChange={kind => {
      const at = time || '02:00'
      if (kind === 'daily') update({ kind: 'daily', time: at })
      else if (kind === 'days') update({ kind: 'days', time: at, days: model.kind === 'days' ? model.days : [...weekDays] })
      else if (kind === 'hourly') update({ kind: 'hourly', time: at, intervalHours: model.kind === 'hourly' ? model.intervalHours : 2 })
      else if (kind === 'minutes') update({ kind: 'minutes', intervalMinutes: 15 })
    }} />
    <div className="space-y-1">
      {model.kind === 'days' && <div className="space-y-2">
        <div role="group" aria-label={tx('Günler')} className="flex flex-wrap gap-2">
          {weekDays.map((day, index) => <Button key={day} type="button" size="sm" className="rounded-full" variant={days.includes(day) ? 'default' : 'outline'} aria-pressed={days.includes(day)} disabled={!schedule.enabled} onClick={() => apply(current => {
            const currentModel = current.draft ?? readSchedule(current.schedule.cronExpression)
            const currentDays = currentModel.kind === 'days' ? currentModel.days : [...weekDays]
            const nextDays = currentDays.includes(day) ? currentDays.filter(item => item !== day) : [...currentDays, day].sort((a, b) => a - b)
            const next: ScheduleModel = { kind: 'days', days: nextDays, time: 'time' in currentModel ? currentModel.time : '02:00' }
            const cron = writeSchedule(next)
            return { draft: next, ...(cron ? { schedule: { ...current.schedule, cronExpression: cron } } : {}) }
          })}>{dayLabels[index]}</Button>)}
        </div>
        {daysError && <p role="alert" className="text-sm text-destructive">{daysError}</p>}
      </div>}
      <FormGrid columns={model.kind === 'minutes' ? 2 : 3}>
        {model.kind !== 'minutes' && <div className="max-w-xs"><TimeField label={model.kind === 'hourly' ? tx('Başlangıç saati') : tx('Saat')} value={time} disabled={!schedule.enabled || model.kind === 'custom'} onChange={value => { if (model.kind !== 'custom') update({ ...model, time: value }) }} /></div>}
        <Field label={tx('Saat dilimi')}>
          {control => <Select {...control} value={schedule.timeZone} disabled={!schedule.enabled} onChange={event => apply(current => ({ schedule: { ...current.schedule, timeZone: event.target.value } }))}>
            {zoneList(schedule.timeZone).map(zone => <option key={zone} value={zone}>{zone}</option>)}
          </Select>}
        </Field>
        <Field label={tx('Gecikme payı (dakika)')} hint={tx('Bilgisayar o saatte kapalıysa yedek bu süre içinde yine alınır.')} error={graceError}>
          {control => <TextInput {...control} type="number" inputMode="numeric" min={1} max={10080} step={1} disabled={!schedule.enabled}
            value={Math.round(schedule.missedRunGraceSeconds / 60) || ''}
            onChange={event => apply(current => ({ schedule: { ...current.schedule, missedRunGraceSeconds: (Number(event.target.value) || 0) * 60 } }))} />}
        </Field>
      </FormGrid>
      {model.kind === 'hourly' && <Segments<number> label={tx('Aralık')} value={model.intervalHours} disabled={!schedule.enabled} options={hourlyIntervals.map(hours => [hours, hours === 1 ? tx('Her saat') : tx('Her {0} saat', { '0': hours })] as const)} onChange={hours => update({ ...model, intervalHours: hours })} />}
      {model.kind === 'minutes' && <Segments<number> label={tx('Aralık')} value={model.intervalMinutes} disabled={!schedule.enabled} options={minuteIntervals.map(minutes => [minutes, tx('Her {0} dakika', { '0': minutes })] as const)} onChange={minutes => update({ ...model, intervalMinutes: minutes })} />}
      {schedule.enabled && next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma: {0}', { '0': formatDateTime(next) })}</p>}
      {schedule.enabled && model.kind === 'custom' && !next && <p className="text-sm text-muted-foreground">{tx('Sonraki çalışma kaydedilmiş zamanlamadan okunur.')}</p>}
    </div>
    <div className="flex items-center justify-between gap-4 border-t border-border pt-3">
      <div className="min-w-0 space-y-0.5">
        <p className="text-sm font-medium text-foreground">{tx('Zamanlama etkin')}</p>
        <p id={lockId} className="text-sm text-muted-foreground">{locked ? tx('Tam yedek zamanlaması zincir için zorunlu.') : switchDescriptions[backupType]}</p>
      </div>
      <Switch id={switchId} aria-label={tx('{0} zamanlaması etkin', { '0': statusLabel('backupType', backupType) })} aria-describedby={locked ? lockId : undefined} checked={schedule.enabled} disabled={locked} onChange={event => onToggle(event.target.checked)} />
    </div>
  </div>
}

export function ScheduleQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const { values, saved } = form
  const { pending, close, toggle, confirm } = useBackupTypeToggle(form)
  const [now] = useState(() => new Date())
  const row = useOpenRow<BackupType>('Full')
  const why = tx('Yedeklerin ne zaman alınacağını belirleyin.')
  return <>
    <Question compact={Boolean(form.job)} headingLevel={headingLevel} title={<span className="flex items-center gap-2"><Clock aria-hidden className="size-4" />{tx('Yedek zamanlaması')}</span>} why={why}>
      {form.job && <p className="text-sm text-muted-foreground">{why}</p>}
      <SettingRows>
        {values.plan.map(entry => {
          const next = nextOf(entry, saved, now)
          const label = statusLabel('backupType', entry.backupType)
          const summary = <span className="space-y-0.5">
            <span className="block">{entry.schedule.enabled ? schedulePresetLabel(entry.schedule.cronExpression) ?? tx('Özel zamanlama') : tx('Kapalı')}</span>
            {entry.schedule.enabled && next && <span className="block text-xs text-muted-foreground">{tx('Sonraki: {0}', { '0': formatDateTime(next) })}</span>}
          </span>
          return <SettingRow key={entry.backupType} name={label} value={summary}
            action={<Button ref={row.opener(entry.backupType)} type="button" variant="outline" size="sm"
              aria-label={actionName(tx(row.open === entry.backupType ? 'Tamam' : 'Değiştir'), label)}
              onClick={() => row.open === entry.backupType ? row.close() : row.show(entry.backupType)}>
              {row.open === entry.backupType ? tx('Tamam') : tx('Değiştir')}
            </Button>} />
        })}
      </SettingRows>
      {form.errors.plan && <p role="alert" className="text-sm text-destructive">{form.errors.plan}</p>}
      {row.open && entryOf(values, row.open) && <div className="border-t border-border pt-2">
        <ScheduleEntryEditor form={form} backupType={row.open} headingLevel={headingLevel} now={now} onToggle={enabled => toggle(row.open!, enabled)} />
      </div>}
    </Question>
    <CopyOnlyConfirm open={pending !== null} onClose={close} onConfirm={confirm} />
  </>
}

export function BackupTypesQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const { values, discovered } = form
  const { pending, close, toggle, confirm } = useBackupTypeToggle(form)
  if (values.configuration.engine !== 'mssql') return null
  const logEntry = entryOf(values, 'TransactionLog')
  const logOn = logEntry?.schedule.enabled ?? false
  const logModel = logEntry ? readSchedule(logEntry.schedule.cronExpression) : null
  const logMinutes = logModel?.kind === 'minutes' ? logModel.intervalMinutes : logModel?.kind === 'hourly' ? logModel.intervalHours * 60 : 15
  const logSentence = logModel?.kind === 'daily'
    ? tx('Seçtiğiniz ana geri dönebilirsiniz; her gün bir yedek alınırsa en fazla bir günlük veri kaybolur.')
    : logModel && logModel.kind !== 'minutes' && logModel.kind !== 'hourly'
      ? tx('Seçtiğiniz ana geri dönebilirsiniz; en fazla iki işlem günlüğü yedeği arasındaki veri kaybolur.')
      : logMinutes === 15
        ? tx('Seçtiğiniz ana geri dönebilirsiniz; varsayılan ayarda en fazla 15 dakikalık veri kaybolur.')
        : tx('Seçtiğiniz ana geri dönebilirsiniz; en fazla {0} dakikalık veri kaybolur.', { '0': logMinutes })
  const names = values.selected.length ? values.selected : [values.configuration.database]
  const simpleNames = discovered?.databases
    .filter(database => names.some(name => name.toLowerCase() === database.name.toLowerCase()) && database.recoveryModel?.toLowerCase() === 'simple')
    .map(database => database.name) ?? []
  const types: readonly { backupType: BackupType | null; sentence: string }[] = [
    { backupType: null, sentence: tx('Veritabanının tamamını alır; diğer yedeklerin temelidir.') },
    { backupType: 'Differential', sentence: tx('Fark yedeği tam yedekten küçüktür ve daha hızlı alınır.') },
    { backupType: 'TransactionLog', sentence: logSentence },
  ]
  const neutralNotice = <Notice tone="info" title={tx('Kurtarma modeli')}>{tx('İşlem günlüğü yedekleri FULL veya BULK_LOGGED kurtarma modelini ister. Platform bu ayarı değiştirmez.')}</Notice>
  const simpleNotice = <Notice tone="warning" role="alert" title={tx('Veritabanı SIMPLE kurtarma modelinde')}>
    {simpleNames.length === 1 ? tx('Bu veritabanında işlem günlüğü yedeği alınamaz: {0}.', { '0': simpleNames[0] })
      : tx('Bu veritabanlarında işlem günlüğü yedeği alınamaz: {0}.', { '0': simpleNames.join(', ') })}
    {' '}{tx('Veritabanı yöneticisi kurtarma modelini FULL yapmalıdır; işlem günlüğü yedekler sonraki tam yedekten sonra başlar. Platform bu ayarı değiştirmez.')}
  </Notice>
  return <>
    <Question headingLevel={headingLevel} title={tx('Hangi yedekler alınsın?')} why={tx('Tam yedek zaten alınıyor. Arada kaybı azaltmak ister misiniz?')}>
      <div role="group" aria-label={tx('Yedek türleri')} className="divide-y divide-border rounded-lg border border-border">
        {types.map(({ backupType, sentence }) => {
          const label = backupType ? statusLabel('backupType', backupType) : statusLabel('backupType', 'Full')
          const enabled = !backupType || (entryOf(values, backupType)?.schedule.enabled ?? false)
          return <div key={label} className="flex items-center justify-between gap-4 px-4 py-2">
            <div className="min-w-0 space-y-0.5">
              <p className="text-sm font-medium text-foreground">{label}{!backupType && <span className="text-muted-foreground"> · {tx('Zorunlu')}</span>}</p>
              <p className="text-sm text-muted-foreground">{sentence}</p>
            </div>
            {backupType && <Switch aria-label={label} checked={enabled} onChange={event => toggle(backupType, event.target.checked)} className="shrink-0" />}
          </div>
        })}
      </div>
      {form.errors.plan && <p role="alert" className="text-sm text-destructive">{form.errors.plan}</p>}
      <div className="mt-5 space-y-3">
        {logOn && (simpleNames.length ? simpleNotice : neutralNotice)}
        {values.confirmAnchor && <Notice tone="info">{tx('Bağımsız kopya kapalı. Sıradaki tam yedek, sonraki fark ve işlem günlüğü yedeklerinin temeli olur.')}</Notice>}
      </div>
    </Question>
    <CopyOnlyConfirm open={pending !== null} onClose={close} onConfirm={confirm} />
  </>
}

export function RetentionQuestion({ form, headingLevel }: Props) {
  useLanguage()
  const { saved, values, set } = form
  const { retention } = values
  const customSaved = saved.retention.enabled && !retentionPresets.some(([seconds]) => seconds === saved.retention.keepForSeconds)
  const setRetention = (next: typeof retention) => set({ retention: next })
  return <Question compact={Boolean(form.job)} headingLevel={headingLevel} title={form.job ? tx("Yedek saklama") : tx("Yedekler ne kadar süre saklansın?")} why={tx("Süresi dolan yedekler silinir; böylece depolama alanı gereksiz yere dolmaz.")}>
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
      {form.job && JSON.stringify(retention) !== JSON.stringify(saved.retention) && <p className="text-sm text-muted-foreground md:col-span-2">{tx("Yeni süre mevcut yedeklere de uygulanır. Süreyi kısaltırsanız daha eski yedekler silinir.")}</p>}
    </FormGrid>
  </Question>
}

export function ScheduleStep({ form, headingLevel, part, onPartChange }: Props & { part: SchedulePart; onPartChange: (value: SchedulePart | undefined) => void }) {
  useLanguage()
  const allowed = form.values.configuration.engine === 'mssql' ? (['types', 'schedules', 'protection'] as const) : (['schedules', 'protection'] as const)
  return <div className="space-y-2">
    <Tabs label={tx('Zamanlama ve koruma bölümleri')} idPrefix="wizard-schedule" value={part} items={allowed.map(value => ({ value, label: tx(partLabels[value]) }))}
      onChange={value => onPartChange(value === 'types' ? undefined : value)} />
    <div role="tabpanel" id={`wizard-schedule-panel-${part}`} aria-labelledby={`wizard-schedule-tab-${part}`}>
      {part === 'types' && <BackupTypesQuestion form={form} headingLevel={headingLevel} />}
      {part === 'schedules' && <ScheduleQuestion form={form} headingLevel={headingLevel} />}
      {part === 'protection' && <div className="space-y-5"><RetentionQuestion form={form} headingLevel={headingLevel} /><ProtectionStep form={form} headingLevel={headingLevel} /></div>}
    </div>
  </div>
}
