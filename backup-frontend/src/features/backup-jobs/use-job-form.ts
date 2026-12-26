import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { getAgents } from '@/features/agents/api'
import { discoveredConfiguration } from '@/features/discovery/job-prefill'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { useSaveBackupJob } from '@/features/backup-jobs/hooks'
import type { FieldErrors } from '@/features/backup-jobs/job-field-kit'
import { initialValues, planForEngine, resetSource, switchEngine, type Engine, type EngineMemory, type JobPrefill, type JobValues } from '@/features/backup-jobs/job-form-values'
import { stepOfField, validateJob, type EditSection } from '@/features/backup-jobs/job-wizard-model'
import { useTenantConnections, useTenantProviders } from '@/features/storage-connections/hooks'
import { connectionUnavailableReason, managedStorageDestination, primaryDestination, resolveDestinationConnection } from '@/features/storage-connections/job-connection-picker-utils'
import type { BackupConfiguration, BackupJob, BackupJobInput } from '@/features/backup-jobs/types'
import { ApiError } from '@/lib/api/client'
import { isUncertainError } from '@/lib/idempotency-key'
import { errorMessage, failureMessage } from '@/lib/api/failure-messages'
import { beginDesktopAction } from '@/lib/desktop-only'

export type CreatedJob = { id: string; name: string }
export function useJobForm({ job, prefill, onSaved }: { job?: BackupJob; prefill?: JobPrefill; onSaved?: (created: readonly CreatedJob[]) => void }) {
  const { tenantId } = useTenant()
  const navigate = useNavigate()
  const save = useSaveBackupJob(job?.id)
  const agents = useQuery({ queryKey: ['tenant', tenantId, 'agents'], queryFn: ({ signal }) => getAgents(tenantId, signal) })
  const [saved, setSaved] = useState(() => initialValues(job, prefill))
  const [values, setValues] = useState(saved)
  const [results, setResults] = useState<Record<string, string>>({})
  const [discovered, setDiscovered] = useState<DiscoveryInstanceDetail | null>(prefill?.databases.length ? prefill.instance : null)
  const [clientErrors, setClientErrors] = useState<FieldErrors>({})
  const engines = useRef<EngineMemory>({})
  const saving = useRef(false)
  const uncertain = useRef(new Map<string, BackupJobInput>())
  const createdJobs = useRef<CreatedJob[]>([])
  const [finished, setFinished] = useState(false)
  const connections = useTenantConnections()
  const providers = useTenantProviders()
  const connectionItems = connections.data?.items ?? []
  const providerItems = providers.data?.items ?? []
  const { configuration, selected } = values
  const primary = primaryDestination(configuration)
  const target = resolveDestinationConnection(primary, connectionItems)
  const targetProvider = providerItems.find(item => item.providerType === target?.providerType)
  const savedPrimary = job && primaryDestination(job.configuration)
  const existingTarget = Boolean(savedPrimary && (savedPrimary.storageConnectionId ?? null) === (primary.storageConnectionId ?? null) && savedPrimary.storageProvider === primary.storageProvider)
  const pickerPending = connections.isPending || providers.isPending
  const pickerError = connections.error ?? providers.error
  const targetBlocked = !existingTarget && Boolean(connectionUnavailableReason(target, targetProvider))
  const cannotSave = pickerPending || Boolean(pickerError) || targetBlocked
  const multi = selected.length > 1
  const saveError = multi ? null : save.error
  const serverErrors: FieldErrors = saveError instanceof ApiError ? { ...Object.fromEntries(Object.entries(saveError.fields).map(([field, code]) => [field.replace(/^schedule\./, ''), failureMessage(code)])), ...(saveError.field ? { [saveError.field.replace(/^schedule\./, '')]: errorMessage(saveError) } : {}) } : {}
  const stillInvalid = Object.keys(clientErrors).length ? validateJob(values).errors : {}

  function refreshConnections() {
    void connections.refetch()
    void providers.refetch()
  }
  const set = (patch: Partial<JobValues> | ((current: JobValues) => Partial<JobValues>)) => {
    setFinished(false)
    if (save.error) save.reset()
    setValues(current => ({ ...current, ...(typeof patch === 'function' ? patch(current) : patch) }))
  }
  const setConfiguration = (next: BackupConfiguration) => set(current => ({ configuration: next, portDraft: next.port === current.configuration.port ? current.portDraft : undefined }))
  function changeEngine(engine: Engine) {
    if (engine === configuration.engine) return
    const next = switchEngine(configuration, engines.current, engine)
    engines.current = next.memory
    set(current => ({ configuration: next.configuration, portDraft: undefined, selected: [], plan: planForEngine(current.plan, engine) }))
    setResults({})
  }
  function chooseSourceKind(kind: 'database' | 'files') {
    if (values.sourceKind === kind) return
    const engine = kind === 'files' ? 'file-system' : 'mssql'
    if (engine !== configuration.engine) {
      const next = switchEngine(configuration, engines.current, engine)
      engines.current = next.memory
      set(current => ({ configuration: next.configuration, portDraft: undefined, plan: planForEngine(current.plan, engine) }))
    }
    setDiscovered(null)
    set({ sourceMode: kind === 'files' ? 'manual' : 'discovery', sourceKind: kind, agentId: '', selected: [], portDraft: undefined })
    setResults({})
  }
  function chooseAgent(agentId: string) {
    if (agentId === values.agentId) return
    setDiscovered(null)
    set({ agentId, selected: [], portDraft: undefined, configuration: values.agentId ? resetSource(configuration) : { ...configuration, encrypt: true, trustServerCertificate: false } })
    setResults({})
  }
  function applyDiscovery(instance: DiscoveryInstanceDetail, databases: string[]) {
    setDiscovered(instance)
    set({ agentId: instance.agentId, portDraft: undefined, configuration: discoveredConfiguration(configuration, instance, databases), selected: databases })
    setResults({})
  }
  function clearDiscovery() {
    setDiscovered(null)
    set({ selected: [], portDraft: undefined, configuration: resetSource(configuration) })
    setResults({})
  }
  const [adopted, setAdopted] = useState(false)
  const managed = !job ? managedStorageDestination(connectionItems, providerItems) : null
  const adoptable = connectionItems.find(item => item.id === managed?.storageConnectionId)
  const adoptableLocation = providerItems.find(item => item.providerType === adoptable?.providerType)?.executionLocation
  if (!adopted && !primary.storageConnectionId && values.configuration.destinations === saved.configuration.destinations && adoptable && adoptableLocation) {
    setAdopted(true)
    const adopt = (current: JobValues): JobValues => ({ ...current, configuration: { ...current.configuration, destinations: current.configuration.destinations.map(item => item.isPrimary ? { ...item, storageProvider: adoptable.providerType, storageConnectionId: adoptable.id, storageExecutionLocation: adoptableLocation } : item) } })
    setValues(adopt)
    setSaved(adopt)
  }
  const listPath = `/tenants/${tenantId}/backup-jobs`
  useEffect(() => {
    if (!finished) return
    void navigate(listPath)
  }, [finished, listPath, navigate])
  function finish(created: readonly CreatedJob[]) {
    setSaved(values)
    if (onSaved) onSaved(created)
    else setFinished(true)
  }
  function restart(next?: BackupJob) {
    const fresh = next ? initialValues(next) : saved
    setSaved(fresh)
    setValues(fresh)
    setClientErrors({})
    save.reset()
  }
  function submit(section?: EditSection) {
    if (saving.current || cannotSave) return
    saving.current = true
    const { name, agentId, enabled, plan, overlap, retry, retention } = values
    const input: BackupJobInput = { name, agentId, configuration, retryPolicy: retry, overlapPolicy: overlap, ...(!job ? { enabled } : {}), plan: { entries: plan.map(entry => ({ backupType: entry.backupType, schedule: entry.schedule })), ...(values.confirmAnchor ? { confirmNextFullIsAnchor: true } : {}) }, retention }
    if (multi) { void createMany(input); return }
    save.mutate(section ? { section, base: saved, values } : job ? { input, base: saved, values } : input, {
      onSuccess: created => finish([{ id: created.id, name }]),
      onError: error => {
        if (error instanceof ApiError && ['storage_connection_disabled', 'storage_connection_unavailable'].includes(error.reason ?? error.code ?? '')) refreshConnections()
      },
      onSettled: () => { saving.current = false },
    })
  }
  async function createMany(input: BackupJobInput) {
    const outcome = { ...results }
    const created = createdJobs.current
    const endAction = beginDesktopAction()
    if (!endAction) { saving.current = false; return }
    try {
    for (const database of selected.filter(item => outcome[item] !== 'ok')) {
      const request = uncertain.current.get(database) ?? { ...input, name: `${input.name} – ${database}`, configuration: { ...input.configuration, database } }
      try {
        const savedJob = await save.mutateAsync(request)
        created.push({ id: savedJob.id, name: request.name })
        uncertain.current.delete(database)
        outcome[database] = 'ok'
      } catch (error) {
        if (isUncertainError(error)) uncertain.current.set(database, request)
        else uncertain.current.delete(database)
        outcome[database] = errorMessage(error)
      }
      setResults({ ...outcome })
    }
    } finally { endAction() }
    setResults({ ...outcome })
    saving.current = false
    if (selected.every(item => outcome[item] === 'ok')) finish(created)
  }

  useEffect(() => {
    if (!Object.keys(clientErrors).length) return
    document.querySelector<HTMLElement>('form [aria-invalid="true"]')?.focus()
  }, [clientErrors])

  return {
    job, tenantId, listPath, saved, values, restart, set, setConfiguration, changeEngine, chooseSourceKind, chooseAgent, applyDiscovery, clearDiscovery, discovered, prefillInstanceId: prefill?.instance.id,
    agents, agent: agents.data?.find(item => item.agentId === values.agentId),
    picker: { connections: connectionItems, providers: providerItems, pending: pickerPending, error: pickerError, existingTarget, onRefresh: refreshConnections },
    cannotSave, results, failedCount: Object.values(results).filter(value => value !== 'ok').length,
    save, saveError, serverErrors, clientErrors, setClientErrors, errors: { ...serverErrors, ...Object.fromEntries(Object.entries(clientErrors).filter(([field]) => field in stillInvalid)) } as FieldErrors,
    errorSteps: [...new Set(Object.keys(serverErrors).map(stepOfField).filter(step => step !== undefined))],
    dirty: JSON.stringify(values) !== JSON.stringify(saved), submit,
  }
}
export type JobFormState = ReturnType<typeof useJobForm>
