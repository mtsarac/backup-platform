import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel } from '@/lib/status'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { useClientTable } from '@/features/lists/use-client-table'
import type { ReplicaRepairOperation, ReplicationDestination, ReplicationHealth } from '@/features/artifacts/types'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { storageProviderLabel } from '@/features/storage-connections/labels'

export function ReplicationBadge({ replication }: { replication?: ReplicationHealth | null }) {
  useLanguage()
  if (!replication) return null
  return <StatusBadge domain="replication" status={replication.status} />
}

function replicationCounts(replication: ReplicationHealth): string {
  return tx("{0} / {1} doğrulanmış replika gerekli · {2} hedef", { "0": replication.verifiedReplicas, "1": replication.requiredVerifiedReplicas, "2": replication.destinationCount })
}

export function ReplicationSummary({ replication }: { replication?: ReplicationHealth | null }) {
  useLanguage()
  if (!replication) return null
  return <span className="inline-flex flex-wrap items-center gap-2"><ReplicationBadge replication={replication} /><span className="text-xs text-muted-foreground">{replicationCounts(replication)}</span></span>
}

type DestinationSortKey = 'provider' | 'state'

function DestinationTable({ replication, onRepair, repairingDestinationId, canRepair, repairs }: {
  replication: ReplicationHealth
  onRepair?: (destination: ReplicationDestination) => void
  repairingDestinationId?: string | null
  canRepair?: boolean
  repairs?: ReplicaRepairOperation[] | null
}) {
  useLanguage()
  const [state, setState] = useState('')
  const states = [...new Set(replication.destinations.map((destination) => destination.state))]
  const table = useClientTable<ReplicationDestination, DestinationSortKey>({
    rows: replication.destinations,
    searchText: (destination) => [storageProviderLabel(destination.storageProvider), statusLabel('destination', destination.state), destination.failureCode ? failureMessage(destination.failureCode) : '', destination.isPrimary ? tx('Birincil') : ''].join(' '),
    sortValue: (destination, key) => key === 'provider' ? storageProviderLabel(destination.storageProvider) : destination.state,
    first: { provider: 'asc', state: 'asc' },
    defaultSort: { key: 'provider', dir: 'asc' },
    filter: state ? (destination) => destination.state === state : undefined,
  })
  const repairFor = (destination: ReplicationDestination) => {
    const matches = repairs?.filter((repair) => destination.storageConnectionId ? repair.storageConnectionId === destination.storageConnectionId : repair.storageProvider === destination.storageProvider)
    return matches && matches.length > 0 ? matches[0] : null
  }
  const isRepairing = (destination: ReplicationDestination) => repairingDestinationId === (destination.storageConnectionId ?? destination.storageProvider) || (destination.storageConnectionId !== null && repairingDestinationId === destination.storageConnectionId)
  const details = (destination: ReplicationDestination) => {
    const repair = repairFor(destination)
    const isAutoPending = repair?.status === 'Pending' && Boolean(repair.nextRetryAt)
    const isExhausted = Boolean(repair?.isExhausted)
    return <div className="space-y-1 text-sm">
      {destination.state === 'Failed' && destination.failureCode && <p className="text-error">{failureMessage(destination.failureCode)} <span className="text-muted-foreground">· {destination.failureCode}</span></p>}
      {destination.objectMayRemain && destination.replicaStatus !== 'Quarantined' && <p className="text-warning">{tx("Hedefte tamamlanmamış bir dosya kalmış olabilir; saklama süreci bu dosyayı da kaldırır.")}</p>}
      {destination.replicaStatus === 'Quarantined' && <p className="text-warning">{tx("Bu replika karantinaya alınmıştır; sahipliği doğrulanmadan otomatik veya manuel olarak silinmez.")}</p>}
      {isAutoPending && <p className="font-medium text-warning">{tx("Otomatik yeniden deneme bekleniyor (Deneme")}{' '}{repair.attemptCount} / {repair.maxAttempts}){repair.nextRetryAt && tx(" · Sonraki: {0}", { "0": formatDateTime(repair.nextRetryAt) })}{repair.lastFailureCode && tx(" · Son hata: {0}", { "0": failureMessage(repair.lastFailureCode) })}</p>}
      {isExhausted && <p className="font-medium text-error">{tx("Yeniden deneme sınırına ulaşıldı (")}{repair?.attemptCount ?? 5} / {repair?.maxAttempts ?? 5}){repair?.lastFailureCode && tx(" · Son hata: {0}", { "0": failureMessage(repair.lastFailureCode) })}</p>}
    </div>
  }
  const columns: Column<ReplicationDestination>[] = [
    { key: 'provider', header: tx('Sağlayıcı'), sortable: true, wrap: true, render: (destination) => <span className="font-medium text-foreground">{storageProviderLabel(destination.storageProvider)}{destination.isPrimary && <span className="ml-2 text-xs text-muted-foreground">{tx("Birincil")}</span>}</span> },
    { key: 'state', header: tx('Durum'), sortable: true, render: (destination) => <StatusBadge domain="destination" status={destination.state} className="whitespace-nowrap" /> },
    { key: 'details', header: tx('Ayrıntı'), wrap: true, render: details },
    ...(onRepair ? [{ key: 'repair', header: tx('İşlem'), render: (destination: ReplicationDestination) => canRepair && destination.state !== 'Verified'
      ? <Button size="sm" variant="outline" disabled={isRepairing(destination)} onClick={() => onRepair(destination)}>{isRepairing(destination) ? tx('Onarılıyor…') : tx('Onar')}</Button>
      : '-' }] : []),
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

export function ReplicationSection({
  replication,
  onRepair,
  repairingDestinationId,
  canRepair,
  repairs
}: {
  replication?: ReplicationHealth | null
  onRepair?: (destination: ReplicationDestination) => void
  repairingDestinationId?: string | null
  canRepair?: boolean
  repairs?: ReplicaRepairOperation[] | null
}) {
  useLanguage()
  if (!replication) return null
  return (
    <Section card flush={replication.destinations.length > 0} title={tx("Replikasyon")} description={replicationCounts(replication)} actions={<ReplicationBadge replication={replication} />}>
      <div className="space-y-3">
        {replication.status === 'Degraded' && <Notice tone="warning">{tx("Yedek kullanılabilir ve politika karşılanıyor; mevcut doğrulanmış replikalardan indirme ve geri yükleme yapılabilir.")}</Notice>}
        {replication.status === 'InsufficientReplicas' && <Notice tone="warning">{tx("Politikanın gerektirdiği replika sayısına ulaşılamadı; ancak mevcut doğrulanmış replikalardan indirme ve geri yükleme mümkündür.")}</Notice>}
        {replication.status === 'Unavailable' && <ErrorNotice what={tx("Hiçbir hedefte doğrulanmış kopya yok; indirme ve geri yükleme kullanılamaz.")} dataImpact={tx("Bu yedekten şu anda veri kurtarılamaz.")} action={tx("Replikasyon hedeflerini kontrol edip onarmayı deneyin.")} />}
        {replication.destinations.length > 0 && <DestinationTable replication={replication} onRepair={onRepair} repairingDestinationId={repairingDestinationId} canRepair={canRepair} repairs={repairs} />}
      </div>
    </Section>
  )
}
