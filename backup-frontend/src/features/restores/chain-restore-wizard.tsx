import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { ApiError } from '@/lib/api/client'
import { describeError } from '@/lib/api/failure-messages'
import { chainReasonText } from './chain-reason-messages'
import { useIdempotencyKey } from '@/lib/idempotency-key'
import { restorePath } from '@/lib/routes'
import { statusLabel } from '@/lib/status'
import { Stepper } from '@/components/ui/stepper'
import { Section, Facts, Fact } from '@/components/ui/section'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { EmptyState } from '@/components/ui/empty-state'
import { Field } from '@/components/ui/field'
import { Select } from '@/components/ui/text-input'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { WizardFooter } from '@/components/ui/wizard-footer'
import type { BackupJob } from '@/features/backup-jobs/types'
import { useRestore, useRestorePoints, useRestoreTargets, useChainRestorePrecheck, useStartChainRestore, useStartRestoreDiscovery, useStartRestorePrecheck } from './hooks'
import { PrecheckResults } from './precheck-results'
import { RestoreTargetStep } from './restore-target-step'
import { RestoreModeStep } from './restore-mode-step'
import { ChainMomentStep } from './chain-moment-step'
import { ChainPlanParts } from './chain-plan-parts'
import type { RestoreMode, RestoreOptions, RestorePlanPartView, RestorePlanPrecheckRequest, RestorePlanPrecheckView, RestorePointTargetResolution, RestoreTarget } from './types'
import { restoreModeLabel } from './presentation'
import { dayBoundsInZone, dayRangesFromResolution, emptyResolution, formatInstantWithSeconds, isValidTimeZone, markedDays, resolveLocalTime, wallClock } from './chain-moment'
const momentReasons: Record<string, true> = { 'source-time-zone-unknown': true, 'before-coverage': true, 'after-coverage': true, 'between-coverage': true, future: true, 'bulk-logged': true, 'no-restorable-path': true }


function latestMoment(paths: readonly { latestAt: string }[]): string | null {
  return paths.reduce<string | null>((latest, path) => latest === null || Date.parse(path.latestAt) > Date.parse(latest) ? path.latestAt : latest, null)
}

function isPlanPrecheck(value: unknown): value is RestorePlanPrecheckView {
  return typeof value === 'object' && value !== null && 'precheckId' in value && 'parts' in value && Array.isArray(value.parts) && 'outcome' in value
}

function toTargetResolution(view: RestorePlanPrecheckView): RestorePointTargetResolution {
  return { outcome: 'Uncovered', requestedAt: view.requestedAt, effectiveAt: null, chainId: null, members: [],
    nearestBefore: view.nearestBefore, nearestAfter: view.nearestAfter, reason: view.reason }
}

function chainPlanTechnicalItems(parts: readonly RestorePlanPartView[], extra: readonly TechnicalItem[] = []): TechnicalItem[] {
  return [
    ...extra,
    ...parts.flatMap((part) => [
      { label: tx('{0}. parça türü', { '0': part.ordinal }), value: statusLabel('backupType', part.backupType) },
      { label: tx('{0}. parça kimliği', { '0': part.ordinal }), value: part.artifactId },
      { label: tx('{0}. parça LSN aralığı', { '0': part.ordinal }), value: `${part.firstLsn} - ${part.lastLsn}` },
      { label: tx('{0}. parça zamanı (UTC)', { '0': part.ordinal }), value: part.at },
    ]),
  ]
}

export function ChainRestoreWizard({ tenantId, job, initialAt, earliestAt, windowLatestAt }: { tenantId: string; job: BackupJob; initialAt?: string; earliestAt?: string; windowLatestAt?: string }) {
  useLanguage()
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
  const instancePrefix = useId()
  const fullZone = job.plan?.entries.find((entry) => entry.backupType === 'Full')?.schedule.timeZone
  const timeZone = isValidTimeZone(fullZone) ? fullZone : 'UTC'
  const requestedAt = initialAt ?? searchParams.get('at') ?? undefined
  const validInitialAt = requestedAt && !Number.isNaN(Date.parse(requestedAt)) ? new Date(Math.floor(Date.parse(requestedAt) / 1000) * 1000).toISOString() : null
  const [now] = useState(() => Date.now())
  const earliestMs = earliestAt && Number.isFinite(Date.parse(earliestAt)) ? Date.parse(earliestAt) : Number.NEGATIVE_INFINITY
  const latestMs = windowLatestAt && Number.isFinite(Date.parse(windowLatestAt)) ? Date.parse(windowLatestAt) : now
  const latestEnd = Math.max(now, latestMs) + 1000
  const latestRange = { from: new Date(Math.max(earliestMs, latestEnd - 365 * 86_400_000)).toISOString(), to: new Date(latestEnd).toISOString() }
  const [step, setStep] = useState<'moment' | 'target' | 'confirm'>('moment')
  const [choice, setChoice] = useState<'latest' | 'specific'>(validInitialAt || searchParams.get('moment') === 'specific' ? 'specific' : 'latest')
  const [day, setDay] = useState(() => wallClock(validInitialAt ?? new Date(), timeZone).day)
  const [time, setTime] = useState(() => validInitialAt ? wallClock(validInitialAt, timeZone).time : '00:00:00')
  const [chosenUtc, setChosenUtc] = useState<string | null>(validInitialAt)
  const [dstDialog, setDstDialog] = useState(false)
  const [momentRejection, setMomentRejection] = useState<RestorePlanPrecheckView | null>(null)
  const dayTouched = useRef(Boolean(validInitialAt))
  const dayInitialized = useRef(Boolean(validInitialAt))
  const [shownMonth, setShownMonth] = useState(() => day.slice(0, 7))
  const monthDay = `${shownMonth}-01`
  const nextMonth = shownMonth.slice(5, 7) === '12' ? `${Number(shownMonth.slice(0, 4)) + 1}-01-01` : `${shownMonth.slice(0, 4)}-${String(Number(shownMonth.slice(5, 7)) + 1).padStart(2, '0')}-01`
  const monthBounds = dayBoundsInZone(monthDay, timeZone)
  const nextMonthBounds = dayBoundsInZone(nextMonth, timeZone)
  const monthRange = monthBounds && nextMonthBounds ? { from: monthBounds.fromUtc, to: nextMonthBounds.fromUtc } : latestRange

  const base = useRestorePoints({ jobId: job.id, from: monthRange.from, to: monthRange.to })
  const latestQuery = useRestorePoints({ jobId: job.id, from: latestRange.from, to: latestRange.to, latest: true })
  const latestAt = latestQuery.data?.target?.effectiveAt ?? latestMoment(latestQuery.data?.paths ?? [])

  useEffect(() => {
    if (dayInitialized.current || !latestAt || dayTouched.current) return
    dayInitialized.current = true
    const initialDay = wallClock(latestAt, timeZone).day
    setDay(initialDay)
    setShownMonth(initialDay.slice(0, 7))
    const ranges = dayRangesFromResolution(base.data ?? emptyResolution, initialDay, timeZone)
    setTime(ranges.ranges[0]?.start || '00:00:00')
  }, [latestAt, base.data, timeZone])

  const monthEmpty = choice === 'specific' && !base.isFetching && !base.isPlaceholderData && Boolean(base.data) && markedDays(base.data!, timeZone).size === 0
  const effectiveDay = monthEmpty ? '' : day
  const effectiveTime = monthEmpty ? '' : time
  const effectiveChosenUtc = monthEmpty ? null : chosenUtc

  const candidates = useMemo(() => choice === 'specific' ? resolveLocalTime(effectiveDay, effectiveTime, timeZone) : [], [choice, effectiveDay, effectiveTime, timeZone])
  const activeCandidate = candidates.find((candidate) => candidate.utc === effectiveChosenUtc) ?? candidates[0]
  const activeUtc = choice === 'specific' ? activeCandidate?.utc ?? null : null
  const bounds = useMemo(() => dayBoundsInZone(effectiveDay, timeZone), [effectiveDay, timeZone])

  useEffect(() => {
    const desiredAt = choice === 'specific' ? activeUtc : null
    const desiredMoment = choice === 'specific' && !activeUtc ? 'specific' : null
    if (searchParams.get('at') === desiredAt && searchParams.get('moment') === desiredMoment) return
    const next = new URLSearchParams(searchParams)
    if (desiredAt) next.set('at', desiredAt)
    else next.delete('at')
    if (desiredMoment) next.set('moment', desiredMoment)
    else next.delete('moment')
    setSearchParams(next, { replace: true })
  }, [choice, activeUtc, searchParams, setSearchParams])
  const targetQuery = useRestorePoints({ jobId: job.id, from: bounds?.fromUtc ?? monthRange.from, to: bounds?.toUtc ?? monthRange.to, at: activeUtc ?? undefined },
    choice === 'specific' && Boolean(activeUtc) && Boolean(bounds))
  const momentRequest = useMemo<RestorePlanPrecheckRequest | null>(() => choice === 'latest' ? { latest: true } : activeUtc ? { latest: false, at: activeUtc } : null, [choice, activeUtc])

  const activeTarget = choice === 'latest' ? latestQuery.data?.target : targetQuery.data?.target
  const anchorArtifactId = momentRejection ? null : activeTarget?.members[0]?.artifactId ?? ''
  const targets = useRestoreTargets(anchorArtifactId ?? '')
  const ownTarget = targets.data?.targets.find((item) => item.jobId === job.id)?.target
  const eligibleAgents = targets.data?.agents.filter((agent) => agent.canRestore && agent.sourceEligible) ?? []
  const [selectedAgentId, setSelectedAgentId] = useState('')
  const chosenAgentId = eligibleAgents.some((agent) => agent.agentId === selectedAgentId) ? selectedAgentId : eligibleAgents[0]?.agentId ?? ''
  const [targetType, setTargetType] = useState<'own' | 'other'>('own')
  const startDiscovery = useStartRestoreDiscovery()
  const discoveryKey = useIdempotencyKey()
  const startAnchorPrecheck = useStartRestorePrecheck()
  const anchorPrecheckKey = useIdempotencyKey()
  const [otherTarget, setOtherTarget] = useState<RestoreTarget>({
    host: '', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false,
  })
  const [trustCertificate, setTrustCertificate] = useState(false)
  const [loginPending, setLoginPending] = useState(false)
  const [mode, setMode] = useState<RestoreMode>('NewDatabase')
  const defaultDatabaseName = `${job.configuration.database}_restored`
  const [targetDatabaseName, setTargetDatabaseName] = useState(defaultDatabaseName)
  const options = useMemo<RestoreOptions>(() => ({ terminateActiveConnections: mode === 'ReplaceExistingDatabase', verifyChecksum: true, verifyBackup: true }), [mode])

  const [discoveryOperation, setDiscoveryOperation] = useState<{ fingerprint: string; id: string } | null>(null)
  const [discoveryError, setDiscoveryError] = useState<unknown>(null)
  const discoveryOperationId = discoveryOperation?.id ?? ''
  const discoveryQuery = useRestore(discoveryOperationId)

  const [anchorPrecheckOperation, setAnchorPrecheckOperation] = useState<string | null>(null)
  const [anchorPrecheckFingerprint, setAnchorPrecheckFingerprint] = useState('')
  const anchorPrecheckQuery = useRestore(anchorPrecheckOperation ?? '')
  const anchorPrecheckData = anchorPrecheckOperation && anchorPrecheckQuery.data?.id === anchorPrecheckOperation ? anchorPrecheckQuery.data : undefined
  const anchorPrecheckPending = Boolean(anchorPrecheckOperation) && (!anchorPrecheckData || ['Pending', 'Leased', 'Running'].includes(anchorPrecheckData.status))
  const anchorPrecheckPassed = anchorPrecheckData?.status === 'Succeeded' && !anchorPrecheckData.result?.preCheck?.some((item) => item.status === 'Failed')
  const anchorPrecheckFailed = Boolean(anchorPrecheckData) && !['Pending', 'Leased', 'Running'].includes(anchorPrecheckData!.status) && !anchorPrecheckPassed

  const [plan, setPlan] = useState<RestorePlanPrecheckView | null>(null)
  const [precheckError, setPrecheckError] = useState<unknown>(null)
  const [changedConfirmation, setChangedConfirmation] = useState(false)
  const precheck = useChainRestorePrecheck()
  const startChain = useStartChainRestore()
  const restoreKey = useIdempotencyKey()
  const [startError, setStartError] = useState<unknown>(null)
  const [replaceDialog, setReplaceDialog] = useState(false)
  const pendingRef = useRef(false)
  const precheckAttemptRef = useRef(0)

  const activeAgent = targets.data?.agents.find((agent) => agent.agentId === chosenAgentId)
  const baseTarget = targetType === 'own' && ownTarget ? ownTarget : otherTarget
  const effectiveTarget: RestoreTarget = { ...baseTarget, trustServerCertificate: baseTarget.trustServerCertificate || trustCertificate }
  const targetValid = Boolean(effectiveTarget.host)
  const databaseNameValid = Boolean(targetDatabaseName.trim())
  const eligibleForRestore = Boolean(momentRequest && anchorArtifactId && activeAgent?.canRestore && activeAgent?.sourceEligible && !targets.isError)
  const discoveryFingerprint = JSON.stringify([chosenAgentId, effectiveTarget])
  const currentDiscovery = discoveryOperation?.fingerprint === discoveryFingerprint
  const discoveryData = currentDiscovery && discoveryQuery.data?.id === discoveryOperationId ? discoveryQuery.data : undefined

  function invalidatePrecheck() {
    setPlan(null)
    setMomentRejection(null)
    setPrecheckError(null)
    setAnchorPrecheckOperation(null)
    setAnchorPrecheckFingerprint('')
    setChangedConfirmation(false)
    setStartError(null)
    precheckAttemptRef.current++
    restoreKey.reset()
  }

  function invalidateDiscovery() {
    setDiscoveryOperation(null)
    setDiscoveryError(null)
    setTrustCertificate(false)
    anchorPrecheckKey.reset()
    invalidatePrecheck()
  }
  const previousAnchor = useRef(anchorArtifactId)
  useEffect(() => {
    if (!anchorArtifactId || previousAnchor.current === anchorArtifactId) return
    previousAnchor.current = anchorArtifactId
    setSelectedAgentId('')
    invalidateDiscovery()
  }, [anchorArtifactId])

  function pickDay(newDay: string) {
    dayTouched.current = true
    setDay(newDay)
    setTime(dayRangesFromResolution(base.data ?? emptyResolution, newDay, timeZone).ranges[0]?.start || '00:00:00')
    setChosenUtc(null)
    invalidatePrecheck()
  }

  function changeTime(value: string) {
    dayTouched.current = true
    setTime(value)
    setChosenUtc(null)
    invalidatePrecheck()
  }

  function pickCandidate(utc: string) {
    setChosenUtc(utc)
    setDstDialog(false)
    invalidatePrecheck()
  }

  function selectInstant(utc: string) {
    const clock = wallClock(utc, timeZone)
    dayTouched.current = true
    setDay(clock.day)
    setShownMonth(clock.day.slice(0, 7))
    setTime(clock.time)
    setChosenUtc(utc)
    setMomentRejection(null)
    invalidatePrecheck()
  }

  function chooseLatest() {
    setChoice('latest')
    invalidatePrecheck()
  }

  function chooseSpecific() {
    setChoice('specific')
    invalidatePrecheck()
  }

  function handlePlanResult(result: RestorePlanPrecheckView, changed: boolean) {
    if (result.outcome === 'Invalid' || !result.precheckId || !result.parts.length) {
      invalidatePrecheck()
      if (result.reason && momentReasons[result.reason]) {
        setChoice('specific')
        setMomentRejection(result)
        setStep('moment')
      } else {
        setPrecheckError(result)
        setStep('target')
      }
      return
    }
    setPlan(result)
    setChangedConfirmation(changed)
    setStep('confirm')
  }

  async function triggerDiscovery() {
    if (!eligibleForRestore || !targetValid || loginPending || !anchorArtifactId || pendingRef.current) return
    const request = { agentId: chosenAgentId, target: { ...effectiveTarget } }
    const fingerprint = discoveryFingerprint
    const key = discoveryKey.keyFor(request)
    pendingRef.current = true
    setDiscoveryError(null)
    try {
      const result = await startDiscovery.mutateAsync({ artifactId: anchorArtifactId ?? '', request, idempotencyKey: key })
      discoveryKey.settle()
      setDiscoveryOperation({ fingerprint, id: result.id })
    } catch (error) {
      discoveryKey.settle(error)
      setDiscoveryError(error)
    } finally {
      pendingRef.current = false
    }
  }

  async function runChainPrecheck(anchorId: string) {
    if (!eligibleForRestore || !momentRequest || precheck.isPending) return
    const attempt = ++precheckAttemptRef.current
    try {
      const result = await precheck.mutateAsync({ jobId: job.id, request: { ...momentRequest, anchorPrecheckId: anchorId } })
      if (attempt !== precheckAttemptRef.current) return
      handlePlanResult(result, false)
    } catch (error) {
      if (attempt === precheckAttemptRef.current) setPrecheckError(error)
    }
  }

  async function triggerTargetPrecheck(trust = trustCertificate) {
    if (!eligibleForRestore || !targetValid || !databaseNameValid || loginPending || !anchorArtifactId || startAnchorPrecheck.isPending) return
    if (anchorPrecheckData && anchorPrecheckPassed && anchorPrecheckFingerprint === discoveryFingerprint) {
      void runChainPrecheck(anchorPrecheckData.id)
      return
    }
    const target = { ...effectiveTarget, trustServerCertificate: effectiveTarget.trustServerCertificate || trust }
    const request = { agentId: chosenAgentId, target, databaseName: targetDatabaseName.trim(), mode, options: { ...options } }
    const fingerprint = discoveryFingerprint
    invalidatePrecheck()
    setAnchorPrecheckFingerprint(fingerprint)
    try {
      const result = await startAnchorPrecheck.mutateAsync({ artifactId: anchorArtifactId, request, idempotencyKey: anchorPrecheckKey.keyFor(request) })
      anchorPrecheckKey.settle()
      setAnchorPrecheckOperation(result.id)
    } catch (error) {
      anchorPrecheckKey.settle(error)
      setPrecheckError(error)
    }
  }


  function start() {
    if (!plan?.precheckId || !eligibleForRestore || !targetValid || !databaseNameValid || loginPending || startChain.isPending || pendingRef.current) return
    if (mode === 'ReplaceExistingDatabase') {
      setStartError(null)
      setReplaceDialog(true)
      return
    }
    void executeStart()
  }

  async function executeStart() {
    if (!plan?.precheckId || pendingRef.current) return
    const request = {
      precheckId: plan.precheckId,
      agentId: chosenAgentId,
      target: { ...effectiveTarget },
      databaseName: targetDatabaseName.trim(),
      mode,
      confirmOverwrite: mode === 'ReplaceExistingDatabase' ? targetDatabaseName.trim() : undefined,
      options: { ...options },
    }
    pendingRef.current = true
    setStartError(null)
    const key = restoreKey.keyFor(request)
    try {
      const result = await startChain.mutateAsync({ jobId: job.id, request, idempotencyKey: key })
      restoreKey.settle()
      navigate(restorePath(tenantId, result.id))
    } catch (error) {
      restoreKey.settle(error)
      if (error instanceof ApiError && error.status === 409 && (error.code === 'plan_changed' || error.code === 'precheck_rejected')) {
        const fresh = error.precheck
        if (isPlanPrecheck(fresh)) {
          handlePlanResult(fresh, true)
        } else if (momentRequest) {
          try {
            const result = await precheck.mutateAsync({ jobId: job.id, request: { ...momentRequest, precheckId: plan.precheckId } })
            handlePlanResult(result, true)
          } catch (retryError) {
            setStartError(retryError)
          }
        } else setStartError(error)
      } else {
        setStartError(error)
      }
    } finally {
      pendingRef.current = false
      setReplaceDialog(false)
    }
  }

  const stepLabels = [tx('Hangi ana?'), tx('Nereye ve nasıl'), tx('Onay')]
  const current = step === 'moment' ? 0 : step === 'target' ? 1 : 2
  const covered = choice === 'latest' ? Boolean(latestAt) : !momentRejection && targetQuery.data?.target?.outcome === 'Covered'
  const canLeaveMoment = Boolean(momentRequest && covered && !targetQuery.isError && !latestQuery.isError)
  const chosenMoment = choice === 'latest' && latestAt ? formatInstantWithSeconds(latestAt, timeZone) : activeUtc ? formatInstantWithSeconds(activeUtc, timeZone) : '-'
  const effectiveMoment = plan?.effectiveAt ? formatInstantWithSeconds(plan.effectiveAt, timeZone) : chosenMoment
  const shownTargetResolution = momentRejection ? toTargetResolution(momentRejection) : activeUtc ? targetQuery.data?.target : undefined
  const reasonText = isPlanPrecheck(precheckError) ? chainReasonText(precheckError.reason)
    : precheckError instanceof ApiError ? chainReasonText(precheckError.code) ?? describeError(precheckError, 'restore').what
    : undefined
  const momentError = base.isError ? null : latestQuery.error ?? targetQuery.error
  const momentRetry = latestQuery.error ? () => void latestQuery.refetch() : () => void targetQuery.refetch()

  return <div className="space-y-5">
    <Stepper steps={stepLabels} current={current} />
    {!isValidTimeZone(fullZone) && <Notice tone="warning">{tx('Saat dilimi bilinmediği için zamanlar UTC gösterilir.')}</Notice>}
    {base.isError && <ErrorNotice title={tx('Geri yükleme noktaları alınamadı.')} error={base.error} onRetry={() => void base.refetch()} />}

    {step === 'moment' && <>
      {base.isPending && !base.data ? <Section title={tx('Hangi ana?')}><p role="status" className="text-sm text-muted-foreground">{tx('Yükleniyor…')}</p></Section>
        : !latestQuery.isFetching && !base.isFetching && latestQuery.data && latestMoment(latestQuery.data.paths) === null && !base.isError && !latestQuery.isError ? <EmptyState message={tx('Bu iş için henüz geri yüklenebilir bir yedek yok.')} />
          : <>
            {momentError && <ErrorNotice title={tx('Geri yükleme noktaları alınamadı.')} error={momentError} onRetry={momentRetry} />}
            <ChainMomentStep
              timeZone={timeZone}
              resolution={base.data}
              dayResolution={shownMonth === effectiveDay.slice(0, 7) ? base.data : targetQuery.data}
              targetResolution={shownTargetResolution}
              latestAt={latestAt}
              choice={choice}
              day={effectiveDay}
              time={effectiveTime}
              candidates={candidates}
              selectedCandidateUtc={effectiveChosenUtc}
              pending={base.isPending || targetQuery.isFetching || precheck.isPending}
              onChoice={(next) => next === 'latest' ? chooseLatest() : chooseSpecific()}
              onDay={pickDay}
              month={shownMonth} onMonthChange={setShownMonth} monthLoading={base.isPending || base.isFetching}
              minMonth={earliestAt && Number.isFinite(Date.parse(earliestAt)) ? wallClock(earliestAt, timeZone).day.slice(0, 7) : undefined}
              maxMonth={latestAt ? wallClock(latestAt, timeZone).day.slice(0, 7) : undefined}
              onTime={changeTime}
              onCandidate={pickCandidate}
              onSelectInstant={selectInstant}
              onBack={() => navigate(`/tenants/${tenantId}/backup-jobs/${job.id}`)}
              onContinue={() => {
                if (choice === 'specific' && candidates.length > 1) setDstDialog(true)
                else if (canLeaveMoment) setStep('target')
              }}
            />
          </>}
    </>}

    {step === 'target' && <>
      {eligibleAgents.length === 0 && <ErrorNotice title={tx('Geri yükleme yapılabilecek bir bilgisayar yok')}
        what={chainReasonText(targets.data?.agents.find((agent) => agent.rejectionCode)?.rejectionCode) ?? tx('Hiçbir yedekleme bilgisayarı bu yedeği geri yükleyemiyor.')} />}
      <RestoreModeStep
        instancePrefix={instancePrefix}
        isPg={false}
        mode={mode}
        targetDatabaseName={targetDatabaseName}
        databaseNameValid={databaseNameValid}
        discoveryData={discoveryData}
        discoveryError={discoveryError}
        discoveryQueryError={discoveryQuery.error}
        currentDiscovery={currentDiscovery}
        discoveryRetryable={discoveryError instanceof ApiError && discoveryError.status >= 500}
        discoveryStarting={startDiscovery.isPending}
        discoveryScanning={startDiscovery.isPending || discoveryQuery.isFetching}
        precheckError={precheckError && !reasonText ? precheckError : null}
        precheckRetryable={precheckError instanceof ApiError && precheckError.status >= 500}
        precheckBlocked={precheckError != null}
        precheckStarting={startAnchorPrecheck.isPending || anchorPrecheckPending || precheck.isPending}
        restoreStarting={startChain.isPending}
        eligibleForRestore={eligibleForRestore}
        targetValid={targetValid}
        loginPending={loginPending}
        checkPanel={precheckError ? reasonText
          ? <Notice tone="warning" role="alert" title={tx('Bu an için ön kontrol geçemedi')}>{reasonText}</Notice>
          : <ErrorNotice error={precheckError} scope="restore" onRetry={() => void triggerTargetPrecheck()} />
          : anchorPrecheckData ? <div className="space-y-2">
            <h3 className="text-sm font-semibold text-foreground">{tx('Hedef sunucu ön kontrolü')}</h3>
            <PrecheckResults compact data={anchorPrecheckData}
              failed={anchorPrecheckFailed} passed={anchorPrecheckPassed} onRecheck={() => void triggerTargetPrecheck()}
              recheckDisabled={startAnchorPrecheck.isPending || anchorPrecheckPending || precheck.isPending}
              trust={{ note: tx('Bu güven yalnızca bu geri yükleme için geçerlidir; sertifika kaydedilmez.'), pending: startAnchorPrecheck.isPending,
                onConfirm: () => void triggerTargetPrecheck(true) }} /></div> : null}
        target={<div className="space-y-3">
          {eligibleAgents.length > 1 && <Field label={tx('Yedekleme bilgisayarı')}>
            {(control) => <Select {...control} value={chosenAgentId} onChange={(event) => { invalidateDiscovery(); setSelectedAgentId(event.target.value) }}>
              {eligibleAgents.map((agent) => <option key={agent.agentId} value={agent.agentId}>{agent.hostName ?? agent.agentId}</option>)}
            </Select>}
          </Field>}
          <RestoreTargetStep
            tenantId={tenantId}
            instancePrefix={instancePrefix}
            isPg={false}
            engineName="SQL Server"
            ownTarget={ownTarget}
            selectedAgentId={chosenAgentId}
            targetType={targetType}
            otherTarget={otherTarget}
            invalidateDiscovery={invalidateDiscovery}
            setTargetType={(next) => { setTrustCertificate(false); setTargetType(next) }}
            changeOtherTarget={(value) => { invalidateDiscovery(); setOtherTarget(value) }}
            onLoginPendingChange={setLoginPending}
          />
        </div>}
        onSelectNewDatabase={() => { if (mode !== 'NewDatabase') { invalidateDiscovery(); setMode('NewDatabase'); setTargetDatabaseName(defaultDatabaseName) } }}
        onSelectReplaceExisting={() => {
          if (mode !== 'ReplaceExistingDatabase') { invalidateDiscovery(); setMode('ReplaceExistingDatabase'); setTargetDatabaseName(job.configuration.database) }
          void triggerDiscovery()
        }}
        onRefreshDiscovery={() => void triggerDiscovery()}
        changeDatabaseName={(value) => { invalidatePrecheck(); setTargetDatabaseName(value) }}
        onBack={() => { setPrecheckError(null); setStep('moment') }}
        onContinue={() => void triggerTargetPrecheck()}
      />
    </>}

    {step === 'confirm' && plan && <>
      <Section title={tx('Onay')}>
        <div className="space-y-4">
          <Facts>
            <Fact label={tx('Geri yükleme anı')}>{choice === 'latest' ? `${tx('En son hal')} · ${effectiveMoment}` : effectiveMoment}</Fact>
            <Fact label={tx('Saat dilimi')}>{timeZone}</Fact>
            <Fact label={tx('Hedef sunucu')}>{effectiveTarget.host}{effectiveTarget.port ? `:${effectiveTarget.port}` : ''}</Fact>
            <Fact label={tx('Geri yüklenecek veritabanı')}>{targetDatabaseName.trim()}</Fact>
            <Fact label={tx('Yedekleme bilgisayarı')}>{activeAgent?.hostName ?? chosenAgentId}</Fact>
            <Fact label={tx('Yöntem')}>{restoreModeLabel(mode)}</Fact>
          </Facts>
          {changedConfirmation && <Notice tone="warning" title={tx('Plan değişti; yeni kontrolü onaylayın')}>
            <p>{chainReasonText(plan.reason) ?? tx('Geri yükleme planı kontrol sonrasında değişti.')}</p>
          </Notice>}
          <ChainPlanParts parts={plan.parts} timeZone={timeZone} />
          <TechnicalDetails items={chainPlanTechnicalItems(plan.parts, [
            { label: tx('Ön kontrol kimliği'), value: plan.precheckId ?? '-' },
            { label: tx('İstenen an (UTC)'), value: momentRequest?.at ?? tx('En son hal') },
            { label: tx('Geçerli an (UTC)'), value: plan.effectiveAt ?? '-' },
          ])} />
        </div>
      </Section>
      {startError && <ErrorNotice error={startError} scope="restore" />}
      <WizardFooter back={<Button type="button" variant="outline" onClick={() => { setStartError(null); setStep('target') }}>{tx('← Geri')}</Button>}>
        <Button type="button" variant={mode === 'ReplaceExistingDatabase' ? 'destructive' : 'default'}
          disabled={!eligibleForRestore || startChain.isPending || pendingRef.current} onClick={start}>
          {startChain.isPending ? tx('Geri yükleme başlatılıyor…') : changedConfirmation ? tx('Yeni planı onayla ve başlat') : tx('Geri yüklemeyi başlat')}
        </Button>
      </WizardFooter>
    </>}

    <ConfirmDialog destructive={false} open={dstDialog} onClose={() => setDstDialog(false)} title={tx('Saat değişiminde geri yükleme anını onayla')}
      consequence={{
        what: tx('{0} anına geri yüklenecek.', { '0': chosenMoment }),
        who: tx('Seçilen an hedef veritabanının içeriğini belirler.'),
        reversible: tx('Onaylamadan önce diğer saati seçebilirsiniz.'),
      }}
      confirmLabel={tx('Bu anı onayla')} pending={false} onConfirm={() => {
        setDstDialog(false)
        if (canLeaveMoment) setStep('target')
      }} />

    <ConfirmDialog destructive open={replaceDialog} onClose={() => setReplaceDialog(false)} title={tx('Mevcut veritabanı değiştirilsin mi?')}
      consequence={{
        what: tx('{0} veritabanındaki güncel veriler silinir ve yedekteki verilerle değiştirilir.', { '0': targetDatabaseName.trim() }),
        who: tx('Bu veritabanını kullanan herkes ve uygulama etkilenir.'),
        reversible: tx('Hayır. Eski veriler geri getirilemez.'),
      }}
      name={targetDatabaseName.trim()} pending={startChain.isPending} error={startError} errorScope="restore"
      onConfirm={() => void executeStart()} confirmLabel={tx('Üzerine yaz ve geri yükle')} />
  </div>
}
