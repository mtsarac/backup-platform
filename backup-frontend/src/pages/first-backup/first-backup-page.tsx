import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { QueryState } from '@/components/data/query-state'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { linkClass } from '@/components/ui/form-styles'
import { PageHeader } from '@/components/ui/page-header'
import { Stepper } from '@/components/ui/stepper'
import { useAgents } from '@/features/agents/hooks'
import { useRunBackupJob } from '@/features/backup-jobs/hooks'
import { JobWizard } from '@/features/backup-jobs/job-wizard'
import { jobSteps, stepLabel } from '@/features/backup-jobs/job-wizard-model'
import type { CreatedJob } from '@/features/backup-jobs/use-job-form'
import { awaitingCapabilities, CAPABILITY_POLL_MS } from '@/features/first-backup/first-backup-model'
import { ComputerStep } from '@/features/first-backup/computer-step'
import { ProgressStep } from '@/features/first-backup/progress-step'
import { PlanGate } from '@/features/subscription/plan-access-notice'
import { useDesktopPage } from '@/hooks/use-large-screen'
import { useTenant } from '@/features/tenancy/use-tenant'

export function FirstBackupPage() {
  useLanguage()
  const { large, available } = useDesktopPage()
  const { tenantId } = useTenant()
  const base = `/tenants/${tenantId}`
  const agents = useAgents(tenantId, false, list => awaitingCapabilities(list) ? CAPABILITY_POLL_MS : false)
  const [wizardStep, setWizardStep] = useState(0)
  const [created, setCreated] = useState<readonly CreatedJob[] | null>(null)
  const needComputer = Boolean(agents.data && agents.data.length === 0 && !created)
  const current = needComputer ? 0 : created ? jobSteps.length - 1 : wizardStep
  return <div className="space-y-6">
    <PageHeader crumbs={[{ label: tx('Ana sayfa'), to: base }, { label: tx('İlk yedek') }]} title={tx('İlk yedeğinizi alın')} description={tx('Bilgisayarınızı seçin, yedeklenecek veriyi işaretleyin ve başlayın.')} />
    {!large && <>
      <DesktopNotice />
      <Link to={base} className={linkClass}>{tx('Ana sayfa')}</Link>
    </>}
    {available && <div hidden={!large}><PlanGate>
      <Stepper steps={jobSteps.map(item => stepLabel(item))} current={current} />
      <QueryState isPending={agents.isPending} error={agents.error}>
        {needComputer
          ? <ComputerStep tenantId={tenantId} onOnline={() => { void agents.refetch() }} />
          : created
            ? <FirstBackupRun jobs={created} base={base} />
            : <JobWizard key={`${tenantId}:first-backup`} firstBackup showStepper={false} stepIndex={wizardStep} onStepIndexChange={setWizardStep} onSaved={jobs => setCreated(jobs)} />}
      </QueryState>
    </PlanGate></div>}
  </div>
}

function FirstBackupRun({ jobs, base }: { jobs: readonly CreatedJob[]; base: string }) {
  useLanguage()
  const { run } = useRunBackupJob()
  const [runIds, setRunIds] = useState<Record<string, string>>({})
  const [failure, setFailure] = useState<unknown>(null)
  const started = useRef(false)
  useEffect(() => {
    if (started.current) return
    started.current = true
    void (async () => {
      const ids: Record<string, string> = {}
      for (const job of jobs) {
        try { ids[job.id] = (await run(job.id))?.id ?? '' } catch (error) { setFailure(error); break }
        setRunIds({ ...ids })
      }
    })()
  }, []) // oxlint-disable-line react-hooks/exhaustive-deps -- starts each created job once
  const startedJobs = jobs.filter(job => runIds[job.id])
  return <>
    {failure ? <ErrorNotice title={tx('İlk yedek başlatılamadı')} error={failure} />
      : startedJobs.length < jobs.length && <p role="status" className="text-sm text-muted-foreground">{tx('İlk yedek başlatılıyor…')}</p>}
    {startedJobs.length > 0 && <ProgressStep items={startedJobs.map(job => ({ key: job.id, name: job.name }))} runIds={runIds} base={base} />}
  </>
}
