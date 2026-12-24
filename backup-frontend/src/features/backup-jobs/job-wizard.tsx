import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { Stepper } from '@/components/ui/stepper'
import { WizardFooter } from '@/components/ui/wizard-footer'
import { DiscardChangesLink } from '@/features/backup-jobs/discard-changes-link'
import { draftValues, type JobDraft, type JobPrefill } from '@/features/backup-jobs/job-form-values'
import { jobSteps, stepLabel, validateJob, validateStep, wizardStepOf, type JobStep, type StepErrors } from '@/features/backup-jobs/job-wizard-model'
import { SourceStep } from '@/features/backup-jobs/steps/source-step'
import { StorageStep } from '@/features/backup-jobs/steps/storage-step'
import { ScheduleStep, type SchedulePart } from '@/features/backup-jobs/steps/schedule-step'
import { ReviewStep } from '@/features/backup-jobs/steps/summary-step'
import { LiveSummary } from '@/features/backup-jobs/live-summary'
import { useJobForm, type CreatedJob } from '@/features/backup-jobs/use-job-form'
import { oneOf, useUrlParams } from '@/features/lists/url-params'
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
  const { get, update: updateParams } = useUrlParams()
  const allowedParts: readonly SchedulePart[] = values.configuration.engine === 'mssql' ? ['types', 'schedules', 'protection'] : ['schedules', 'protection']
  const part = oneOf(get('part'), allowedParts) ?? allowedParts[0]!
  const setPart = (next: SchedulePart | undefined) => updateParams({ part: next })
  const partForErrors = (errors: StepErrors): SchedulePart | undefined => {
    if (errors.copyOnly || errors.plan) return 'types'
    if (Object.keys(errors).some(key => key.startsWith('schedule') || key.includes('cronExpression') || key.includes('missedRunGraceSeconds'))) return 'schedules'
    return undefined
  }
  const last = step === 'review'

  useEffect(() => {
    if (!mounted.current) { mounted.current = true; return }
    headingRef.current?.focus()
  }, [index])

  function go(target: JobStep) {
    setClientErrors({})
    if (target !== 'schedule-protection') setPart(undefined)
    goToIndex(jobSteps.indexOf(target))
  }
  function back() {
    if (step === 'schedule-protection') {
      const position = allowedParts.indexOf(part)
      if (position > 0) { setPart(allowedParts[position - 1]); return }
      setPart(undefined)
      go(jobSteps[index - 1]!)
      return
    }
    if (last) { go('schedule-protection'); setPart(allowedParts.at(-1)!); return }
    go(jobSteps[index - 1]!)
  }
  const [addingStorage, setAddingStorage] = useState<string | null>(null)
  useEffect(() => {
    if (addingStorage === null) return
    const returnState: { draft: JobDraft } = { draft: { values: draftValues(values), discovered: form.discovered, step } }
    void navigate(`/tenants/${form.tenantId}/storage/connections/new${addingStorage ? `?provider=${addingStorage}` : ''}`, { state: { returnTo: `/tenants/${form.tenantId}/backup-jobs/new`, returnState } })
  }, [addingStorage]) // oxlint-disable-line react-hooks/exhaustive-deps -- runs once per click, with the values of that render
  function advance() {
    if (step === 'schedule-protection') {
      const position = allowedParts.indexOf(part)
      if (position < allowedParts.length - 1) { setPart(allowedParts[position + 1]); return }
      const found = validateStep(step, values)
      if (Object.keys(found).length) {
        setClientErrors(found)
        const errorPart = partForErrors(found)
        if (errorPart) setPart(errorPart)
        return
      }
      setPart(undefined)
      go(jobSteps[index + 1]!)
      return
    }
    const found = validateStep(step, values)
    if (Object.keys(found).length) setClientErrors(found)
    else go(jobSteps[index + 1]!)
  }
  function submit() {
    const { firstInvalid } = validateJob(values)
    if (firstInvalid) {
      const target = wizardStepOf(firstInvalid)
      go(target)
      const found = validateStep(target, values)
      setClientErrors(found)
      if (target === 'schedule-protection') {
        const errorPart = partForErrors(found)
        if (errorPart) setPart(errorPart)
      }
    }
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
        {step === 'storage' && <StorageStep form={form} />}
        {step === 'schedule-protection' && <ScheduleStep form={form} headingLevel={3} part={part} onPartChange={setPart} />}
        {last && <ReviewStep form={form} onGo={section => go(wizardStepOf(section))} onAddStorage={() => setAddingStorage('')} />}
        {saveError && <ErrorNotice title={tx("İş kaydedilemedi")} error={saveError}
          control={errorSteps.length > 0 ? <div className="flex flex-wrap gap-2">{[...new Set(errorSteps.map(wizardStepOf))].map(item => <Button key={item} type="button" variant="outline" size="sm" aria-label={actionName(tx("Adıma git"), stepLabel(item))} onClick={() => go(item)}>{tx("Adıma git")}</Button>)}</div> : undefined} />}
        <WizardFooter
          back={index > 0 && <Button type="button" variant="outline" disabled={save.isPending} onClick={back}>{tx("Geri")}</Button>}
          cancel={<DiscardChangesLink to={form.listPath} dirty={form.dirty && addingStorage === null} />}>
          {last ? <Button key="save" type="submit" size="lg" disabled={save.isPending || form.cannotSave}>{save.isPending ? tx('Kaydediliyor…') : form.failedCount > 0 ? tx('Başarısızları yeniden dene') : firstBackup ? tx('Yedeklemeyi oluştur ve ilk yedeği başlat') : tx('Kaydet')}</Button> : <Button key="next" type="submit">{tx("İleri")}</Button>}
        </WizardFooter>
      </div>
      {!last && <LiveSummary form={form} position={`${index + 1} / ${jobSteps.length}`} label={stepLabel(step)} />}
    </div>
  </form>
}
