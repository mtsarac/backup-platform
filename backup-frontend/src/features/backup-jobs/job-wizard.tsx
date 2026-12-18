import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { Stepper } from '@/components/ui/stepper'
import { WizardFooter } from '@/components/ui/wizard-footer'
import { DiscardChangesLink } from '@/features/backup-jobs/discard-changes-link'
import { draftValues, type JobDraft, type JobPrefill } from '@/features/backup-jobs/job-form-values'
import { jobSteps, stepLabel, validateJob, validateStep, wizardStepOf, type JobStep } from '@/features/backup-jobs/job-wizard-model'
import { SourceStep } from '@/features/backup-jobs/steps/source-step'
import { StorageStep } from '@/features/backup-jobs/steps/storage-step'
import { ScheduleStep } from '@/features/backup-jobs/steps/schedule-step'
import { ProtectionStep } from '@/features/backup-jobs/steps/protection-step'
import { ReviewStep } from '@/features/backup-jobs/steps/summary-step'
import { LiveSummary } from '@/features/backup-jobs/live-summary'
import { useJobForm, type CreatedJob } from '@/features/backup-jobs/use-job-form'
import { actionName } from '@/lib/accessible-name'

export function JobWizard({ prefill, draft, storageConnectionId, firstBackup = false, showStepper = true, stepIndex, onStepIndexChange, onSaved }: {
  prefill?: JobPrefill; draft?: JobDraft; storageConnectionId?: string
  firstBackup?: boolean; showStepper?: boolean; stepIndex?: number; onStepIndexChange?: (index: number) => void
  onSaved?: (created: readonly CreatedJob[]) => void
}) {
  useLanguage()
  const navigate = useNavigate()
  const form = useJobForm({ prefill, draft, storageConnectionId, onSaved })
  const { values, save, saveError, errorSteps, setClientErrors } = form
  const [internalIndex, setIndex] = useState(draft ? jobSteps.indexOf(draft.step) : 0)
  const index = stepIndex ?? internalIndex
  const step = jobSteps[index]!
  function goToIndex(next: number) { setIndex(next); onStepIndexChange?.(next) }
  const mounted = useRef(false)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const last = step === 'review'

  useEffect(() => {
    if (!mounted.current) { mounted.current = true; return }
    headingRef.current?.focus()
  }, [index])

  function go(target: JobStep) {
    setClientErrors({})
    goToIndex(jobSteps.indexOf(target))
  }
  const [addingStorage, setAddingStorage] = useState<string | null>(null)
  useEffect(() => {
    if (addingStorage === null) return
    const returnState: { draft: JobDraft } = { draft: { values: draftValues(values), discovered: form.discovered, step } }
    void navigate(`/tenants/${form.tenantId}/storage/connections/new${addingStorage ? `?provider=${addingStorage}` : ''}`, { state: { returnTo: `/tenants/${form.tenantId}/backup-jobs/new`, returnState } })
  }, [addingStorage]) // oxlint-disable-line react-hooks/exhaustive-deps -- runs once per click, with the values of that render
  function advance() {
    const found = validateStep(step, values)
    if (Object.keys(found).length) setClientErrors(found)
    else go(jobSteps[index + 1]!)
  }
  function submit() {
    const { firstInvalid } = validateJob(values)
    if (firstInvalid) { go(wizardStepOf(firstInvalid)); setClientErrors(validateStep(wizardStepOf(firstInvalid), values)) }
    else form.submit()
  }
  return <form noValidate className="space-y-5" onSubmit={event => {
    event.preventDefault()
    if (last) submit()
    else advance()
  }}>
    {showStepper && <Stepper steps={jobSteps.map(item => stepLabel(item))} current={index} />}
    <h2 ref={headingRef} tabIndex={-1} className="sr-only">{tx("Adım")}{' '}{index + 1} / {jobSteps.length}: {stepLabel(step)}</h2>
    <div className={last ? undefined : 'grid gap-6 xl:grid-cols-[minmax(0,1fr)_20rem]'}>
      <div className="min-w-0 space-y-5">
        {step === 'source' && <SourceStep form={form} />}
        {step === 'storage' && <StorageStep form={form} onAddStorage={setAddingStorage} />}
        {step === 'schedule-protection' && <>
          <section aria-labelledby="wizard-schedule" className="space-y-5">
            <h2 id="wizard-schedule" className="text-lg font-semibold text-foreground">{tx("Zamanlama")}</h2>
            <ScheduleStep form={form} headingLevel={3} />
          </section>
          <section aria-labelledby="wizard-protection" className="space-y-5 border-t border-border pt-5">
            <h2 id="wizard-protection" className="text-lg font-semibold text-foreground">{tx("Koruma")}</h2>
            <ProtectionStep form={form} headingLevel={3} />
          </section>
        </>}
        {last && <ReviewStep form={form} onGo={section => go(wizardStepOf(section))} onAddStorage={() => setAddingStorage('')} />}
        {saveError && <ErrorNotice title={tx("İş kaydedilemedi")} error={saveError}
          control={errorSteps.length > 0 ? <div className="flex flex-wrap gap-2">{[...new Set(errorSteps.map(wizardStepOf))].map(item => <Button key={item} type="button" variant="outline" size="sm" aria-label={actionName(tx("Adıma git"), stepLabel(item))} onClick={() => go(item)}>{tx("Adıma git")}</Button>)}</div> : undefined} />}
        <WizardFooter
          back={index > 0 && <Button type="button" variant="outline" disabled={save.isPending} onClick={() => go(jobSteps[index - 1]!)}>{tx("Geri")}</Button>}
          cancel={<DiscardChangesLink to={form.listPath} dirty={form.dirty && addingStorage === null} />}>
          {last ? <Button key="save" type="submit" size="lg" disabled={save.isPending || form.cannotSave}>{save.isPending ? tx('Kaydediliyor…') : form.failedCount > 0 ? tx('Başarısızları yeniden dene') : firstBackup ? tx('Yedeklemeyi oluştur ve ilk yedeği başlat') : tx('Kaydet')}</Button> : <Button key="next" type="submit">{tx("İleri")}</Button>}
        </WizardFooter>
      </div>
      {!last && <LiveSummary form={form} position={`${index + 1} / ${jobSteps.length}`} label={stepLabel(step)} />}
    </div>
  </form>
}
