import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { storageProviderLabel } from '@/features/storage-connections/labels'
import { ApiError } from '@/lib/api/client'
import { describeFailure } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import {
  useCompleteTenantDeletion, useForceFinishTenantDeletion, useRequestTenantDeletion, useRetryStoppedTenantDeletion,
  useRetryTenantDeletionReplica, useTenantDeletionReplicas,
} from './hooks'
import { platformPaths } from './paths'
import type { TenantDeletionReplica, TenantDeletionStatus } from './types'

function describe(error: unknown) {
  if (!(error instanceof ApiError)) return error
  if (error.code === 'replicas_pending') return { what: tx("Bazı yedek kopyaları henüz silinmedi. Silme tamamlandığında yeniden deneyin; yedekleme bilgisayarı çevrimdışıysa zorla bitirebilirsiniz.") }
  if (error.code === 'secrets_unverifiable') return { what: tx("Veritabanı parolaları gizli bilgi sağlayıcısında denetlenemedi. Sağlayıcı erişimini düzeltip yeniden deneyin.") }
  if (error.code === 'confirmation_mismatch') return { what: tx("Yazılan ad çalışma alanının adıyla eşleşmiyor.") }
  return error
}

export function TenantDeletionRequest({ tenantId, tenantName }: { tenantId: string; tenantName: string }) {
  useLanguage()
  const [open, setOpen] = useState(false)
  const request = useRequestTenantDeletion(tenantId)
  return <>
    <Section tone="danger" title={tx("Çalışma alanını sil")} description={tx("Kalıcıdır: yedekler, kişiler, bilgisayarlar ve saklanan parolalar silinir.")}
      actions={<Button variant="destructive" onClick={() => { request.reset(); setOpen(true) }}>{tx("Çalışma alanını sil")}</Button>} />
    <ConfirmDialog open={open} onClose={() => setOpen(false)} title={tx("Çalışma alanı silinsin mi?")} name={tenantName} destructive
      consequence={{
        what: tx("“{0}” çalışma alanı silinmeye başlar: girişler ve yedekleme bilgisayarları hemen durur, yedek dosyaları silme bekleme süresinden sonra silinir.", { "0": tenantName }),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları. Başka çalışma alanlarına da bağlı kişiler orada kalır."),
        reversible: tx("Hayır. Başladıktan sonra iptal edilemez."),
      }}
      confirmLabel={tx("Silmeyi başlat")} pending={request.isPending} error={describe(request.error)}
      onConfirm={() => request.mutate(tenantName, { onSuccess: () => setOpen(false) })} />
  </>
}

export function TenantDeletionSummaryLine({ tenantId }: { tenantId: string }) {
  useLanguage()
  return <Notice tone="warning" title={tx("Silme sürüyor")}>
    <Link className={linkClass} to={`${platformPaths.tenant(tenantId)}?tab=deletion`}>{tx("Silme durumunu aç")}</Link>
  </Notice>
}

const replicaListConfig = {
  search: true,
  filters: { state: ['stopped', 'waiting', 'unverified'] },
  sort: { first: { state: 'asc', fileName: 'asc', storageName: 'asc' }, default: { key: 'state', dir: 'asc' } },
  pageSize: 10,
  pageSizes: [10, 25, 50],
} as const

const stateLabels = {
  stopped: () => tx("Silme durdu"),
  waiting: () => tx("Bekliyor"),
  unverified: () => tx("Doğrulanamadı"),
}
type ReplicaState = keyof typeof stateLabels

function reason(replica: TenantDeletionReplica) {
  if (!replica.failureCode) return null
  if (replica.state === 'stopped' && !replica.canRetry && replica.failureCode !== 'agent_revoked')
    return tx("Bu kopyayı yedekleme bilgisayarı siler; buradan yeniden denenemez.")
  return describeFailure(replica.failureCode, 'delete').what
}

export function TenantDeletionPanel({ tenantId, tenantName, status, editable }: { tenantId: string; tenantName: string; status: TenantDeletionStatus; editable: boolean }) {
  useLanguage()
  const navigate = useNavigate()
  const [dialog, setDialog] = useState<'complete' | 'force' | null>(null)
  const state = useListState(replicaListConfig)
  const replicas = useTenantDeletionReplicas(tenantId, toServerQuery(state))
  const retry = useRetryTenantDeletionReplica(tenantId)
  const retryAll = useRetryStoppedTenantDeletion(tenantId)
  const complete = useCompleteTenantDeletion(tenantId)
  const force = useForceFinishTenantDeletion(tenantId)
  const close = () => setDialog(null)
  const left = status.waiting + status.stopped + status.unverified
  const data = replicas.data
  const counts = [tx("{0} silindi · {1} bekliyor · {2} durdu", { "0": status.deleted, "1": status.waiting, "2": status.stopped })]
  if (status.unverified > 0) counts.push(tx("{0} doğrulanamadı", { "0": status.unverified }))
  const columns: Column<TenantDeletionReplica>[] = [
    { key: 'fileName', sortable: true, card: 'title', wrap: true, header: tx("Dosya"), render: replica => <span className="break-all font-mono">{replica.fileName}</span> },
    { key: 'storageName', sortable: true, header: tx("Depolama"), render: replica => replica.storageName ?? storageProviderLabel(replica.provider) },
    { key: 'state', sortable: true, card: 'status', header: tx("Durum"), render: replica => <StatusBadge level={replica.state === 'stopped' ? 'urgent' : 'neutral'}>{stateLabels[replica.state as ReplicaState]()}</StatusBadge> },
    { key: 'reason', wrap: true, header: tx("Neden"), render: replica => <div className="flex items-center justify-between gap-2">
      <span>{reason(replica)}</span>
      {editable && replica.canRetry && <Button variant="outline" size="sm" className="shrink-0" aria-label={tx("Yeniden dene: {0}", { "0": replica.fileName })} disabled={retry.isPending || retryAll.isPending} onClick={() => retry.mutate(replica.replicaId)}>{tx("Yeniden dene")}</Button>}
    </div> },
  ]
  const started = status.requestedAt ? formatDateTime(status.requestedAt) : tx('Bilinmiyor')
  const emptyMessage = data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx("Aramaya uygun kopya yok.") : tx("Bekleyen silme yok.")

  return <div className="space-y-4">
    <Section className="py-4" title={counts.join(' · ')}
      description={left === 0
        ? tx("Başlangıç: {0}. Silmeyi tamamlayabilirsiniz.", { "0": started })
        : tx("Başlangıç: {0}. Kopya kaldığı için silme henüz tamamlanamaz.", { "0": started })}
      actions={editable && <>
        {status.retryable > 0 && <Button variant="outline" disabled={retry.isPending || retryAll.isPending} onClick={() => retryAll.mutate('')}>{tx("Duranları yeniden dene ({0})", { "0": status.retryable })}</Button>}
        <Button variant="outline" disabled={left > 0} onClick={() => { complete.reset(); setDialog('complete') }}>{tx("Silmeyi tamamla")}</Button>
        <Button variant="destructive" onClick={() => { force.reset(); setDialog('force') }}>{tx("Zorla bitir")}</Button>
      </>} />
    {(retry.error ?? retryAll.error) && <ErrorNotice title={tx("Silme yeniden başlatılamadı")} error={retry.error ?? retryAll.error} />}
    <DataTable caption={tx("Silinecek kopyalar")} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={replica => replica.replicaId}
      toolbar={{
        search: { value: state.search, onChange: state.setSearch, label: tx("Kopya ara"), placeholder: tx("Dosya veya depolama adı") },
        facets: [{ key: 'state', label: tx("Durum"), value: state.filters.state, onChange: (value: string) => state.setFilter('state', value),
          options: [{ value: '', label: tx("Tümü") }, ...Object.entries(stateLabels).map(([value, label]) => ({ value, label: label() }))] }],
        onClear: state.filtering ? state.clear : undefined,
      }}
      isPending={replicas.isPending} error={replicas.error} onRetry={() => void replicas.refetch()}
      emptyMessage={emptyMessage} onClearFilters={state.filtering ? state.clear : undefined} columnVisibility={false}
      pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: replicas.isFetching }} />
    <ConfirmDialog open={dialog === 'complete'} onClose={close} title={tx("Silme tamamlansın mı?")} name={tenantName} destructive
      consequence={{
        what: tx("“{0}” çalışma alanının kalan tüm verisi ve saklanan parolaları silinir.", { "0": tenantName }),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları."),
        reversible: tx("Hayır."),
      }}
      confirmLabel={tx("Silmeyi tamamla")} pending={complete.isPending} error={describe(complete.error)}
      onConfirm={() => complete.mutate(tenantName, { onSuccess: () => navigate(platformPaths.tenants) })} />
    <ConfirmDialog open={dialog === 'force'} onClose={close} title={tx("Silme zorla bitirilsin mi?")} name={tenantName} destructive
      consequence={{
        what: tx("Silinemeyen yedek kopyaları kayda geçirilir, sonra çalışma alanı silinir. Depolamada kalabilecek dosya sayısı: {0}.", { "0": left }),
        who: tx("Çalışma alanının tüm kişileri ve yedekleme bilgisayarları."),
        reversible: tx("Hayır."),
      }}
      confirmLabel={tx("Zorla bitir")} pending={force.isPending} error={describe(force.error)}
      onConfirm={() => force.mutate(tenantName, { onSuccess: () => navigate(platformPaths.tenants) })} />
  </div>
}

export function StoppedDeletionsSetting({ tenantId, status, editable = true }: { tenantId: string; status: TenantDeletionStatus; editable?: boolean }) {
  useLanguage()
  const retryAll = useRetryStoppedTenantDeletion(tenantId)
  const agentOwned = status.stopped - status.retryable
  return <SettingRows><SettingRow name={tx("Duran silmeler: {0}", { "0": status.stopped })} value={<div className="space-y-2">
    <div className="flex flex-wrap items-center gap-3">
      {editable && status.retryable > 0 && <Button variant="outline" size="sm" disabled={retryAll.isPending}
        onClick={() => retryAll.mutate('')}>{tx("Silmeyi yeniden başlat")}</Button>}
      {agentOwned > 0 && <span className="text-sm text-muted-foreground">{tx("{0} kopya yedekleme bilgisayarı tarafından silinir; buradan yeniden başlatılamaz.", { "0": agentOwned })}</span>}
    </div>
    {retryAll.error && <ErrorNotice title={tx("Silme yeniden başlatılamadı")} error={retryAll.error} />}
  </div>} /></SettingRows>
}
