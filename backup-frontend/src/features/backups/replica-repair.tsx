import { useEffect, useRef, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { copyKey, repairOf, ReplicationSection } from '@/features/backups/replication'
import { useTenantConnections } from '@/features/storage-connections/hooks'
import { isRepairRunning, useArtifactRepairs, useReplicaRepair } from '@/features/artifacts/hooks'
import type { BackupArtifact, ReplicationDestination, ReplicationHealth } from '@/features/artifacts/types'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { connectionDisplayName, storageProviderLabel } from '@/features/storage-connections/labels'
import { storageQueryKeys } from '@/features/storage/hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { describeError } from '@/lib/api/failure-messages'

export function ReplicaRepair({ artifact, replication }: { artifact: BackupArtifact | undefined; replication: ReplicationHealth }) {
  useLanguage()
  const { tenantId } = useTenant()
  const large = useLargeScreen()
  const queryClient = useQueryClient()
  const id = artifact?.id ?? ''
  const enabled = isFeatureEnabled('replicaRepair') && artifact !== undefined && artifact.state !== 'Deleted'
  const repairs = useArtifactRepairs(tenantId, enabled ? id : '', replication.destinations.some((destination) => destination.state !== 'Verified'))
  const { startRepair, cancelRepair } = useReplicaRepair(tenantId, id)
  const [destination, setDestination] = useState<ReplicationDestination | null>(null)
  const [watchedId, setWatchedId] = useState<string | null>(null)
  const connections = useTenantConnections()
  const names = new Map(connections.data?.items.map((connection) => [connection.id, connectionDisplayName(connection)] as const))
  const pressed = useRef<{ key: string; starts: boolean } | null>(null)
  const watched = repairs.data?.find((repair) => repair.id === watchedId)
  const sources = enabled && large ? artifact.replicas.filter((replica) => replica.verificationState === 'Verified' && replica.status === 'Available') : []
  const canRepair = sources.length > 0
  const repairable = (target: ReplicationDestination) => !['DeletePending', 'Deleting', 'DeleteFailed'].includes(target.replicaStatus ?? '')
    && sources.some((replica) => (target.storageConnectionId ? replica.storageConnectionId !== target.storageConnectionId : replica.storageProvider !== target.storageProvider)
      && (target.storageProvider !== 'local' || ['sftp', 'google-drive', 's3', 'smb', 'ftp'].includes(replica.storageProvider)))
  const nameOf = (target: ReplicationDestination) => (target.storageConnectionId ? names.get(target.storageConnectionId) : undefined) ?? storageProviderLabel(target.storageProvider)
  const finishedShown = watched?.status === 'Succeeded' || watched?.status === 'Cancelled' || watched?.status === 'Failed'

  const finished = repairs.data?.filter((repair) => !isRepairRunning(repair)).map((repair) => repair.id).join()
  const seenFinished = useRef(finished)
  useEffect(() => {
    const previous = seenFinished.current
    seenFinished.current = finished
    if (previous === undefined || finished === undefined || previous === finished) return
    void queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts', 'detail'] })
    void queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-runs'] })
    void queryClient.invalidateQueries({ queryKey: storageQueryKeys.quota(tenantId) })
  }, [finished, queryClient, tenantId])

  useEffect(() => {
    const press = pressed.current
    if (!press || destination) return
    const target = replication.destinations.find((candidate) => copyKey(candidate) === press.key)
    if (!target) return
    const repair = repairOf(target, repairs.data)
    const running = repair !== undefined && isRepairRunning(repair)
    if (press.starts ? !running && target.state !== 'Verified' : running) return
    pressed.current = null
    const timer = window.setTimeout(() => {
      const next = document.querySelector<HTMLElement>(`[data-copy-action="${press.key}"]`) ?? document.querySelector<HTMLElement>(`[data-copy="${press.key}"]`)
      next?.focus()
    })
    return () => window.clearTimeout(timer)
  }, [destination, repairs.data, replication.destinations])

  function start() {
    if (!destination) return
    pressed.current = { key: copyKey(destination), starts: true }
    startRepair.mutate({ storageConnectionId: destination.storageConnectionId, storageProvider: destination.storageProvider }, {
      onError: () => { pressed.current = null },
      onSuccess: (repair) => {
        setDestination(null)
        setWatchedId(repair.id)
      },
    })
  }

  return <>
    {watched?.status === 'Succeeded' && <Notice tone="success">{tx('Replika başarıyla onarıldı ve doğrulandı.')}</Notice>}
    {watched?.status === 'Cancelled' && <Notice tone="success">{tx('Onarım işlemi iptal edildi.')}</Notice>}
    {repairs.error && <ErrorNotice error={repairs.error} onRetry={() => void repairs.refetch()} />}
    {cancelRepair.error && !finishedShown && <ErrorNotice {...describeError(cancelRepair.error, 'repair')} />}
    <ReplicationSection replication={replication}
      repairs={repairs.data}
      onRepair={canRepair && repairs.data ? (target) => { startRepair.reset(); setDestination(target) } : undefined}
      onCancel={enabled && large ? (repairId, target) => {
        pressed.current = { key: copyKey(target), starts: false }
        setWatchedId(repairId)
        cancelRepair.mutate(repairId)
      } : undefined}
      canRepairCopy={repairable}
      cancelling={cancelRepair.isPending}
      names={names} />
    <ConfirmDialog destructive={false} open={destination !== null && canRepair} onClose={() => setDestination(null)} finalFocus={() => !pressed.current} title={tx("Replika onarılsın mı?")}
      consequence={{
        what: tx("Sağlam bir kopyadan {0} hedefine yeni bir kopya aktarılır ve sağlama toplamı doğrulanır.", { "0": destination ? nameOf(destination) : '' }),
        who: tx("Depolama alanı kullanılır. Kaynak kopya korunur."),
        reversible: tx("Evet. Onarım sürerken iptal edebilirsiniz; kaynak kopyanız değişmez."),
      }}
      pending={startRepair.isPending} error={startRepair.error ? describeError(startRepair.error, 'repair') : null} confirmLabel={tx("Onarımı başlat")} onConfirm={start} />
  </>
}
