import { tx, useLanguage } from '@/lib/i18n'
import { useId } from 'react'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { CheckField } from '@/components/ui/check-field'
import { Button } from '@/components/ui/button'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { Fact, Facts, Section, SettingRow, SettingRows } from '@/components/ui/section'
import { BandwidthLimitSection } from '@/features/upload-bandwidth/bandwidth-limit-section'
import { useBandwidthProfiles, useUploadBandwidth } from '@/features/upload-bandwidth/hooks'
import { formatBandwidth } from '@/features/upload-bandwidth/units'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import { fieldKit } from '@/features/backup-jobs/job-field-kit'
import { FormGrid } from '@/features/backup-jobs/job-form-fields'
import { hasNonStandardSettings, initialValues } from '@/features/backup-jobs/job-form-values'
import { summaryInput, summaryRows } from '@/features/backup-jobs/job-summary-rows'
import { editSections, validateEdit, type EditSection } from '@/features/backup-jobs/job-wizard-model'
import { DatabaseSourceGroup, FileSourceGroup } from '@/features/backup-jobs/steps/source-step'
import { ProtectionStep } from '@/features/backup-jobs/steps/protection-step'
import { RetentionQuestion, ScheduleQuestion } from '@/features/backup-jobs/steps/schedule-step'
import { StorageStep } from '@/features/backup-jobs/steps/storage-step'
import { StorageBlockedNotice } from '@/features/backup-jobs/steps/summary-step'
import type { BackupJob } from '@/features/backup-jobs/types'
import { useJobForm, type JobFormState } from '@/features/backup-jobs/use-job-form'
import { FILE_BROWSE_CAPABILITY } from '@/features/file-browsing/types'

function sectionTitle(section: EditSection) {
  switch (section) {
    case 'source': return tx('Kaynak')
    case 'storage': return tx('Hedef')
    case 'schedule': return tx('Zamanlama')
    case 'protection': return tx('Saklama ve şifreleme')
  }
}

function SourceFields({ form }: { form: JobFormState }) {
  useLanguage()
  const warningId = useId()
  const { values, errors, set, setConfiguration, agent, job } = form
  const { configuration } = values
  const { text } = fieldKit(errors)
  const group = { configuration, errors, onChange: setConfiguration, agentId: values.agentId, browseSupported: agent?.capabilities?.some(item => item.identifier === FILE_BROWSE_CAPABILITY && item.support === 'Supported') ?? false }
  return <div className="space-y-4">
    <FormGrid>
      {text('name', tx('İş adı'), values.name, name => set({ name }), false, true)}
    </FormGrid>
    <Facts>
      <Fact label={tx('Yedekleme bilgisayarı')}>{agent?.hostName ?? job?.agentName ?? tx('Adsız bilgisayar')}</Fact>
      <Fact label={tx('Veri türü')}>{configuration.engine === 'file-system' ? tx('Dosya / Klasör') : configuration.engine === 'mssql' ? 'Microsoft SQL Server' : 'PostgreSQL'}</Fact>
    </Facts>
    {configuration.engine === 'file-system' ? <FileSourceGroup {...group} /> : <DatabaseSourceGroup {...group} />}
    {configuration.engine !== 'file-system' && <div className="space-y-1">
      <CheckField label={tx('Bu sunucunun sertifikasına yine de güven')} checked={configuration.trustServerCertificate} disabled={!configuration.encrypt} aria-describedby={warningId}
        onChange={event => setConfiguration({ ...configuration, trustServerCertificate: event.target.checked })} />
      <p id={warningId} className="text-sm text-muted-foreground">{tx('Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.')}</p>
    </div>}
  </div>
}

type Setting = EditSection | 'bandwidth'

export function JobSections({ job, initialEdit, onOpenChange, children }: { job: BackupJob; initialEdit?: EditSection | null; onOpenChange: (open: boolean) => void; children: ReactNode }) {
  useLanguage()
  const large = useLargeScreen()
  const [editing, setEditing] = useState<Setting | null>(() => large && initialEdit ? initialEdit : null)
  const [discarding, setDiscarding] = useState(false)
  const form = useJobForm({ job, onSaved: () => setEditing(null) })
  const limits = useUploadBandwidth()
  const profiles = useBandwidthProfiles()
  const input = summaryInput(form)
  const rows = summaryRows({ ...input, agentLabel: job.agentRevoked ? `${job.agentName ?? tx('Adsız bilgisayar')} · ${tx('Bilgisayar iptal edildi')}` : input.agentLabel, values: initialValues(job) })
    .map(row => job.agentRevoked && row.step === 'schedule' ? { ...row, value: tx('Zamanlanmadı') } : row)
  const heading = useRef<HTMLHeadingElement>(null)
  const openers = useRef(new Map<Setting, HTMLButtonElement | null>())
  const last = useRef<Setting | null>(null)
  useEffect(() => {
    if (editing) heading.current?.focus()
    else if (last.current) openers.current.get(last.current)?.focus()
    last.current = editing
  }, [editing])
  useEffect(() => onOpenChange(editing !== null), [editing, onOpenChange])
  const dirty = editing !== null && editing !== 'bandwidth' && form.dirty
  function begin(setting: Setting) {
    if (setting !== 'bandwidth') form.restart(job)
    setEditing(setting)
  }
  function stop() {
    setDiscarding(false)
    form.restart()
    setEditing(null)
  }
  function submit(event: FormEvent) {
    event.preventDefault()
    if (!large || editing === null || editing === 'bandwidth') return
    const found = validateEdit(editing, form.values)
    form.setClientErrors(found)
    if (Object.keys(found).length === 0) form.submit(editing)
  }
  const change = (setting: Setting, title: string) => large && <Button ref={node => { openers.current.set(setting, node) }} type="button" variant="outline" size="sm" aria-label={tx('Değiştir: {0}', { '0': title })} onClick={() => begin(setting)}>{tx('Değiştir')}</Button>
  const value = (section: EditSection) => {
    const own = rows.filter(row => row.step === section && row.label !== tx('İş adı'))
    if (own.every(row => typeof row.value === 'string')) return own.map(row => own.length > 1 && section !== 'source' ? `${row.label}: ${row.value}` : row.value).join(' · ')
    return own.map(row => <div key={row.label}>{row.value}</div>)
  }
  const limitEntry = limits.data?.jobs?.find(item => item.jobId === job.id)
  const limit = limitEntry?.bytesPerSecond
  const profile = limitEntry?.profileId ? tx('Atanan profil: {0}', { '0': profiles.data?.find(item => item.id === limitEntry.profileId)?.name ?? tx('Profil') }) : null
  const limitText = limits.error ? tx('Bilinmiyor') : !limits.data ? tx('Yükleniyor') : limit == null ? tx('Sınırsız') : formatBandwidth(limit)
  if (editing === 'bandwidth') return <div className="space-y-4">
    <Button type="button" variant="ghost" onClick={() => setEditing(null)}>{tx('İş ayarlarına dön')}</Button>
    <BandwidthLimitSection target={{ scope: 'job', id: job.id }} name={job.name} headingRef={heading} />
  </div>
  if (editing) {
    const title = sectionTitle(editing)
    return <>
      <Section title={title} headingRef={heading}>
        <form noValidate aria-label={title} className="space-y-4" onSubmit={submit}>
          {editing === 'source' && <SourceFields form={form} />}
          {editing === 'storage' && <StorageStep form={form} />}
          {editing === 'schedule' && <ScheduleQuestion form={form} />}
          {editing === 'protection' && <><RetentionQuestion form={form} /><ProtectionStep form={form} /></>}
          {form.cannotSave && editing === 'storage' && <StorageBlockedNotice />}
          {form.saveError && <ErrorNotice title={tx('İş kaydedilemedi')} error={form.saveError} />}
          {hasNonStandardSettings(job) && <p className="text-sm text-muted-foreground">{tx('Bu işte standart dışı gelişmiş ayarlar var; korunuyor.')}</p>}
          {!large && <DesktopNotice />}
          <div data-sticky-actions className="sticky bottom-0 -mx-6 -mb-3 flex flex-wrap items-center gap-2 border-t border-border bg-popover px-6 py-3">
            <Button type="submit" disabled={!large || form.save.isPending || form.cannotSave}>{form.save.isPending ? tx('Kaydediliyor…') : tx('Kaydet')}</Button>
            <Button type="button" variant="outline" disabled={form.save.isPending} onClick={() => dirty ? setDiscarding(true) : stop()}>{tx('Vazgeç')}</Button>
          </div>
        </form>
      </Section>
      <UnsavedChangesGuard dirty={dirty} />
      <DiscardDialog open={discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={() => setDiscarding(false)} onDiscard={stop} />
    </>
  }
  return <>{children}<Section title={tx('İş ayarları')}>
    <SettingRows>
      {editSections.map(section => <SettingRow key={section} name={sectionTitle(section)} value={value(section)} action={change(section, sectionTitle(section))} />)}
      <SettingRow name={tx('Yükleme hızı sınırı')} value={profile ? `${limitText} · ${profile}` : limitText} action={change('bandwidth', tx('Yükleme hızı sınırı'))} />
    </SettingRows>
  </Section></>
}
