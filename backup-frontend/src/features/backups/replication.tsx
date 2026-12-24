import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel, statusMeta } from '@/lib/status'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { useClientTable } from '@/features/lists/use-client-table'
import type { ReplicaRepairOperation, ReplicationDestination, ReplicationHealth } from '@/features/artifacts/types'
import { failureMessage } from '@/lib/api/failure-messages'
import { isRepairRunning } from '@/features/artifacts/hooks'
import { formatBytes, formatDateTime } from '@/lib/format'
import { storageProviderLabel } from '@/features/storage-connections/labels'
import { actionName } from '@/lib/accessible-name'

const isDamaged = (destination: ReplicationDestination) => destination.state !== 'Verified' && destination.state !== 'Failed' && destination.replicaStatus !== null && destination.replicaStatus !== 'Deleted'

export const copyKey = (destination: ReplicationDestination) => destination.storageConnectionId ?? destination.storageProvider

export const repairOf = (destination: ReplicationDestination, repairs: readonly ReplicaRepairOperation[] | undefined) =>
  repairs?.find((repair) => destination.storageConnectionId ? repair.storageConnectionId === destination.storageConnectionId : repair.storageProvider === destination.storageProvider)

const selfResolvingRefusals: Record<string, true> = { quota_exceeded: true, subscription_required: true, subscription_not_active: true, subscription_expired: true, storage_moving: true }

const refusalText = (destination: ReplicationDestination) => {
  const reason = failureMessage(destination.refusalCode, 'repairRefusal')
  const retriesItself = Boolean(selfResolvingRefusals[destination.refusalCode ?? ''])
  if (!destination.refusalAt) return retriesItself
    ? tx("Otomatik onarım başlatılamadı: {0}. Platform kendiliğinden yeniden dener.", { "0": reason })
    : tx("Otomatik onarım başlatılamadı: {0}.", { "0": reason })
  return retriesItself
    ? tx("Otomatik onarım başlatılamadı: {0}. Platform kendiliğinden yeniden dener. Son deneme: {1}.", { "0": reason, "1": formatDateTime(destination.refusalAt) })
    : tx("Otomatik onarım başlatılamadı: {0}. Son deneme: {1}.", { "0": reason, "1": formatDateTime(destination.refusalAt) })
}

export function ReplicationBadge({ replication }: { replication?: ReplicationHealth | null }) {
  useLanguage()
  if (!replication) return null
  const missing = replication.destinationCount - replication.verifiedReplicas
  if (replication.verifiedReplicas === 0 || missing <= 0) return <StatusBadge domain="replication" status={replication.status} />
  const broken = replication.destinations.filter((destination) => destination.state !== 'Verified')
  return <StatusBadge level={statusMeta('replication', replication.status).level}>
    {broken.length > 0 && broken.every(isDamaged) ? tx("{0} kopya hasarlı", { "0": missing }) : tx("{0} kopya eksik", { "0": missing })}
  </StatusBadge>
}

function replicationCounts(replication: ReplicationHealth): string {
  return tx("{0} sağlam kopya var, {1} gerekli", { "0": replication.verifiedReplicas, "1": replication.requiredVerifiedReplicas })
}

export function ReplicationSummary({ replication }: { replication?: ReplicationHealth | null }) {
  useLanguage()
  if (!replication) return null
  return <span className="inline-flex flex-wrap items-center gap-2"><ReplicationBadge replication={replication} /><span className="text-xs text-muted-foreground">{replicationCounts(replication)}</span></span>
}

type DestinationSortKey = 'provider' | 'state'

interface RepairControls {
  repairs?: ReplicaRepairOperation[]
  onRepair?: (destination: ReplicationDestination) => void
  onCancel?: (repairId: string, destination: ReplicationDestination) => void
  canRepairCopy?: (destination: ReplicationDestination) => boolean
  cancelling?: boolean
  names?: ReadonlyMap<string, string>
}

function DestinationTable({ replication, repairs, onRepair, onCancel, canRepairCopy, cancelling, names }: RepairControls & { replication: ReplicationHealth }) {
  useLanguage()
  const [state, setState] = useState('')
  const stateOf = (destination: ReplicationDestination) => {
    const repair = repairOf(destination, repairs)
    return repair && isRepairRunning(repair) ? 'Repairing' : isDamaged(destination) ? 'Damaged' : destination.state
  }
  const nameOf = (destination: ReplicationDestination) => (destination.storageConnectionId ? names?.get(destination.storageConnectionId) : undefined) ?? storageProviderLabel(destination.storageProvider)
  const states = [...new Set(replication.destinations.map(stateOf))]
  const table = useClientTable<ReplicationDestination, DestinationSortKey>({
    rows: replication.destinations,
    searchText: (destination) => [nameOf(destination), storageProviderLabel(destination.storageProvider), statusLabel('destination', stateOf(destination)), destination.failureCode ? failureMessage(destination.failureCode) : '', destination.refusalCode ? failureMessage(destination.refusalCode) : '', destination.isPrimary ? tx('Birincil') : ''].join(' '),
    sortValue: (destination, key) => key === 'provider' ? nameOf(destination) : stateOf(destination),
    first: { provider: 'asc', state: 'asc' },
    defaultSort: { key: 'provider', dir: 'asc' },
    filter: state ? (destination) => stateOf(destination) === state : undefined,
  })
  const details = (destination: ReplicationDestination) => {
    const repair = repairOf(destination, repairs)
    const running = repair !== undefined && isRepairRunning(repair)
    const broken = destination.state !== 'Verified'
    return <div className="space-y-1 text-sm">
      {!running && destination.state === 'Failed' && destination.failureCode && <p className="text-error">{failureMessage(destination.failureCode)}</p>}
      {broken && !running && repair === undefined && destination.refusalCode && <p className="font-medium text-warning">{refusalText(destination)}</p>}
      {destination.objectMayRemain && destination.replicaStatus !== 'Quarantined' && <p className="text-warning">{tx("Hedefte tamamlanmamış bir dosya kalmış olabilir; saklama süreci bu dosyayı da kaldırır.")}</p>}
      {destination.replicaStatus === 'Quarantined' && <p className="text-warning">{tx("Bu replika karantinaya alınmıştır; sahipliği doğrulanmadan otomatik veya manuel olarak silinmez.")}</p>}
      {running && <RunningRepair repair={repair} />}
      {broken && repair?.status === 'Failed' && (repair.isExhausted
        ? <p className="font-medium text-error">{tx("Yeniden deneme sınırına ulaşıldı (")}{repair.attemptCount} / {repair.maxAttempts}){repair.lastFailureCode && tx(" · Son hata: {0}", { "0": failureMessage(repair.lastFailureCode, 'repair') })}</p>
        : <p className="font-medium text-error">{tx("Son onarım başarısız: {0}", { "0": failureMessage(repair.failureCode, 'repair') })}</p>)}
    </div>
  }
  const action = (destination: ReplicationDestination) => {
    const repair = repairOf(destination, repairs)
    if (repair && isRepairRunning(repair)) return onCancel
      ? <Button size="sm" variant="outline" className="aria-disabled:opacity-50" data-copy-action={copyKey(destination)} aria-label={actionName(tx('Onarımı iptal et'), nameOf(destination))}
        aria-disabled={cancelling || Boolean(repair.cancellationRequestedAt)} onClick={() => { if (!cancelling && !repair.cancellationRequestedAt) onCancel(repair.id, destination) }}>{tx('Onarımı iptal et')}</Button>
      : '-'
    return onRepair && destination.state !== 'Verified' && (canRepairCopy?.(destination) ?? true)
      ? <Button size="sm" variant="outline" data-copy-action={copyKey(destination)} aria-label={actionName(tx('Onar'), nameOf(destination))} onClick={() => onRepair(destination)}>{tx('Onar')}</Button>
      : '-'
  }
  const copy = (destination: ReplicationDestination) => {
    const kind = storageProviderLabel(destination.storageProvider)
    const name = nameOf(destination)
    const primary = destination.isPrimary && <span className="ml-2 text-xs text-muted-foreground">{tx("Birincil")}</span>
    return <span tabIndex={-1} data-copy={copyKey(destination)} className="block font-medium text-foreground">
      {name}{name === kind ? primary : <span className="block text-xs font-normal text-muted-foreground">{kind}{primary}</span>}
    </span>
  }
  const columns: Column<ReplicationDestination>[] = [
    { key: 'provider', header: tx('Hedef'), sortable: true, wrap: true, render: copy },
    { key: 'state', header: tx('Durum'), sortable: true, render: (destination) => <StatusBadge domain="destination" status={stateOf(destination)} className="whitespace-nowrap" /> },
    { key: 'details', header: tx('Ayrıntı'), wrap: true, render: details },
    ...(onRepair || onCancel ? [{ key: 'repair', header: tx('İşlem'), render: action }] : []),
  ]
  const stateFacet: DataTableFacet = { key: 'state', label: tx('Durum'), value: state, onChange: setState, options: [{ value: '', label: tx('Tüm durumlar') }, ...states.map((value) => ({ value, label: statusLabel('destination', value) }))] }
  return <DataTable
    rows={table.items}
    columns={columns}
    keyExtractor={(destination) => `${destination.storageProvider}:${destination.storageConnectionId ?? 'default'}`}
    caption={tx('Hedef sonuçları')}
    sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as DestinationSortKey, dir) }}
    toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Ara'), placeholder: tx('Hedef veya durum') }, facets: [stateFacet], active: table.filtering, onClear: () => { table.setSearch(''); setState('') } }}
    emptyMessage={tx("Hedef kaydı bulunamadı.")}
    onClearFilters={table.filtering ? () => { table.setSearch(''); setState('') } : undefined}
    pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Hedef sonuçları') }}
  />
}

function RunningRepair({ repair }: { repair: ReplicaRepairOperation }) {
  useLanguage()
  const progress = repair.cancellationRequestedAt ? tx('Onarımın iptali istendi.')
    : repair.status === 'InProgress' ? tx('Sağlam kopyadan aktarılıyor ve doğrulanıyor')
      : repair.attemptCount > 0 ? null : tx('Onarım sırada bekliyor')
  if (progress) return <p className="font-medium text-foreground">{progress}{repair.status === 'InProgress' && repair.transferredBytes > 0 && tx(" · {0} aktarıldı", { "0": formatBytes(repair.transferredBytes) })}</p>
  return <p className="font-medium text-warning">{tx("Otomatik yeniden deneme bekleniyor (Deneme")}{' '}{repair.attemptCount} / {repair.maxAttempts}){repair.nextRetryAt && tx(" · Sonraki: {0}", { "0": formatDateTime(repair.nextRetryAt) })}{repair.lastFailureCode && tx(" · Son hata: {0}", { "0": failureMessage(repair.lastFailureCode, 'repair') })}</p>
}

export function ReplicationSection({ replication, ...controls }: RepairControls & { replication?: ReplicationHealth | null }) {
  useLanguage()
  if (!replication) return null
  return (
    <Section card flush={replication.destinations.length > 0} title={tx("Kopyalar")} description={replicationCounts(replication)} actions={<ReplicationBadge replication={replication} />}>
      <div className="space-y-3">
        {replication.status === 'Degraded' && <Notice tone="warning">{tx("Yedek kullanılabilir; sağlam kopyalardan indirme ve geri yükleme yapılabilir.")}</Notice>}
        {replication.status === 'InsufficientReplicas' && <Notice tone="warning">{tx("Gereken sayıda sağlam kopya yok; yine de sağlam kopyalardan indirme ve geri yükleme yapılabilir.")}</Notice>}
        {replication.status === 'Unavailable' && <ErrorNotice what={tx("Hiç sağlam kopya yok; indirme ve geri yükleme kullanılamaz.")} dataImpact={tx("Bu yedekten şu anda veri kurtarılamaz.")} action={tx("Onarım için sağlam bir kopya gerekir. Hedef depolamaları kontrol edin.")} />}
        {replication.destinations.length > 0 && <DestinationTable replication={replication} {...controls} />}
      </div>
    </Section>
  )
}
