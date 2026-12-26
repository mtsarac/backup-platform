import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { RefreshCw, ShieldCheck } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { StatusBadge } from '@/components/ui/status-badge'
import { isForbidden } from '@/lib/api/client'
import { Notice } from '@/components/ui/notice'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { QuotaMeter } from '@/features/storage/quota-meter'
import { quotaStates, type StorageUsageRow, type EntitlementStatus } from '@/features/storage/types'
import { platformPaths } from '@/features/platform/paths'
import { linkClass } from '@/components/ui/form-styles'
import { useStorageUsage, useReconcileUsage, useRebuildUsage } from '@/features/platform/storage/hooks'
import { formatBytes, formatDateTime, formatNumber } from '@/lib/format'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const subscriptionStatuses: readonly EntitlementStatus[] = ['Active', 'Suspended', 'Expired', 'NoSubscription']
const listConfig = {
  search: true,
  filters: { quotaState: quotaStates, subscriptionStatus: subscriptionStatuses },
  sort: { first: { tenant: 'asc', used: 'desc', quota: 'desc', state: 'asc' }, default: { key: 'tenant', dir: 'asc' } },
} as const

export function PlatformStoragePage() {
  useLanguage()
  const state = useListState(listConfig)
  const { quotaState, subscriptionStatus } = state.filters
  const query = useStorageUsage({ ...toServerQuery(state), quotaState: quotaState || undefined, subscriptionStatus: subscriptionStatus || undefined })

  const [activeReconcile, setActiveReconcile] = useState<StorageUsageRow | null>(null)
  const [activeRebuild, setActiveRebuild] = useState<StorageUsageRow | null>(null)
  const [statusMessage, setStatusMessage] = useState<string | null>(null)

  const reconcile = useReconcileUsage(activeReconcile?.tenantId ?? '')
  const rebuild = useRebuildUsage(activeRebuild?.tenantId ?? '')

  const data = query.data

  function runReconcile() {
    if (!activeReconcile) return
    setStatusMessage(null)
    reconcile.mutate(undefined, {
      onSuccess: (res) => {
        setActiveReconcile(null)
        setStatusMessage(
          tx("“{0}” için reconcile tamamlandı: {1}.", { "0": activeReconcile.tenantName, "1": res.drifted ? tx('sapma düzeltildi') : tx('sapma yok') }),
        )
      },
    })
  }

  function runRebuild() {
    if (!activeRebuild) return
    setStatusMessage(null)
    rebuild.mutate(undefined, {
      onSuccess: () => {
        setActiveRebuild(null)
        setStatusMessage(tx("“{0}” için kullanım baştan hesaplandı (Rebuild).", { "0": activeRebuild.tenantName }))
      },
    })
  }

  const quotaNames: Record<string, string> = { all: tx("Tümü"), Normal: tx("Yeterli alan var"), Warning: tx("Alan azalıyor"), Critical: tx("Alan dolmak üzere"), OverQuota: tx("Kota doldu"), Unlimited: tx("Limitsiz") }
  const subscriptionNames: Record<string, string> = { all: tx("Tümü"), Active: tx("Etkin"), Suspended: tx("Askıda"), Expired: tx("Süresi doldu"), NoSubscription: tx("Abonelik yok") }
  const columns: Column<StorageUsageRow>[] = [
    {
      key: 'tenant',
      header: tx('Tenant'),
      sortable: true,
      wrap: true,
      render: (row) => (
        <div>
          <Link className={linkClass} to={platformPaths.tenant(row.tenantId)}>
            {row.tenantName}
          </Link>
          {!row.hasUsage && (
            <div className="text-xs text-muted-foreground">{tx("Henüz hesaplanmadı")}</div>
          )}
          {row.hasUsage && !row.usageCurrent && (
            <div><StatusBadge variant="warning" className="mt-0.5">{tx("Kullanım hesabı güncel değil")}</StatusBadge></div>
          )}
        </div>
      ),
    },
    {
      key: 'used',
      header: tx('Kullanılan'),
      sortable: true,
      wrap: true,
      render: (row) => {
        if (!row.hasUsage || row.usedBytes === null) return <span className="text-sm text-muted-foreground">{tx("Henüz hesaplanmadı")}</span>
        const used = row.usedBytes
        const reserved = row.reservedBytes ?? 0
        const limit = row.limitBytes

        return (
          <div className="min-w-0 space-y-1">
            <div className="text-sm font-semibold tabular-nums text-foreground">{formatBytes(used + reserved)}</div>
            {!row.usageCurrent && (
              <div className="text-xs text-muted-foreground">{tx('Son hesaplama')}: {formatDateTime(row.calculatedAt, tx('Bilinmiyor'))}</div>
            )}
            {limit !== null && (
              <QuotaMeter
                usedBytes={used}
                reservedBytes={reserved}
                limitBytes={limit}
                state={row.state ?? 'Normal'}
                label={tx("{0} doluluk oranı", { "0": row.tenantName })}
              />
            )}
          </div>
        )
      },
    },
    {
      key: 'quota',
      header: tx('Limit'),
      sortable: true,
      render: (row) => <span className="text-sm tabular-nums">{row.limitBytes === null ? row.unlimited ? tx('Limitsiz') : tx('Limit tanımlı değil') : formatBytes(row.limitBytes)}</span>,
    },
    {
      key: 'state',
      card: 'status',
      header: tx('Kota durumu'),
      sortable: true,
      render: (row) => (
        <div className="space-y-1">
          {row.state ? <StatusBadge domain="quota" status={row.state} /> : <StatusBadge variant="neutral">{tx("Henüz hesaplanmadı")}</StatusBadge>}
          {!row.newBackupsAllowed && (
            <div>
              <StatusBadge variant="error">
                {row.denialCode === 'quota_exceeded' ? tx('Kota doldu') : tx('Engellendi')}
              </StatusBadge>
            </div>
          )}
        </div>
      ),
    },
  ]
  const rowActions = (row: StorageUsageRow) => <>
    <DropdownMenuItem onClick={() => { reconcile.reset(); setActiveReconcile(row) }}>{tx("Kullanımı doğrula")}</DropdownMenuItem>
    <DropdownMenuItem onClick={() => { rebuild.reset(); setActiveRebuild(row) }}>{tx("Baştan hesapla")}</DropdownMenuItem>
  </>
  const details = (row: StorageUsageRow) => [
    { label: tx("Çalışma alanı kimliği"), value: row.tenantId },
    { label: tx("Plan"), value: row.plan?.name ?? tx("Abonelik yok") },
    { label: tx("Abonelik"), value: row.subscriptionStatus },
    { label: tx("Politika kimliği"), value: row.policy.policyId },
    { label: tx("Politika anahtarı"), value: row.policy.key },
    { label: tx("Politika sürümü"), value: String(row.policy.version) },
    { label: tx("Hesaplama modu"), value: row.accountingMode },
    { label: tx("Uygulama modu"), value: row.enforcementMode },
    { label: tx("Uyarı eşiği (%)"), value: formatNumber(row.warningThreshold) },
    { label: tx("Kritik eşik (%)"), value: formatNumber(row.criticalThreshold) },
    { label: tx("Kullanılan (bayt)"), value: formatNumber(row.usedBytes) },
    { label: tx("Ayrılmış (bayt)"), value: formatNumber(row.reservedBytes) },
    { label: tx("Limit (bayt)"), value: formatNumber(row.limitBytes) },
    { label: tx("Kalan (bayt)"), value: formatNumber(row.remainingBytes) },
    { label: tx("Red kodu"), value: row.denialCode ?? '-' },
    { label: tx("Son hesaplama"), value: formatDateTime(row.calculatedAt, tx('Henüz hesaplanmadı')) },
  ]
  const facets: DataTableFacet[] = [
    { key: 'quotaState', label: tx("Kota durumu"), value: quotaState || 'all', onChange: value => state.setFilter('quotaState', value === 'all' ? '' : value), options: Object.entries(quotaNames).map(([value, label]) => ({ value, label })) },
    { key: 'subscriptionStatus', label: tx("Abonelik"), value: subscriptionStatus || 'all', onChange: value => state.setFilter('subscriptionStatus', value === 'all' ? '' : value), options: Object.entries(subscriptionNames).map(([value, label]) => ({ value, label })) },
  ]
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx("Tenant ara"), placeholder: tx("Tenant adı...") },
    facets,
    onClear: state.filtering ? state.clear : undefined,
  }

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap justify-end gap-2">
        <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw aria-hidden="true" className={`size-4 ${query.isFetching ? 'animate-spin motion-reduce:animate-none' : ''}`} />{tx("Yenile")}</Button>
        <Link to={platformPaths.quotaPolicies} className={buttonVariants({ variant: 'outline' })}><ShieldCheck aria-hidden="true" className="size-4" />{tx("Kota politikaları")}</Link>
      </div>
      {statusMessage && <Notice tone="success">{statusMessage}</Notice>}
      {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : <>
        <p className="text-sm text-muted-foreground">{tx("Gösterilen kullanım, kullanılan ve ayrılmış alanın toplamıdır. Doğrulama ve baştan hesaplama yalnızca kullanım kayıtlarını günceller; yedek dosyalarını silmez.")}</p>
        <DataTable caption={tx("Depolama kullanımı")} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(row) => row.tenantId}
          toolbar={toolbar} rowActions={rowActions} rowActionsLabel={(row) => row.tenantName} details={details}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : tx("Kriterlere uygun tenant kullanımı bulunamadı.")}
          emptyAction={state.filtering ? undefined : <Link className={buttonVariants()} to={platformPaths.tenants}>{tx("Çalışma alanlarını görüntüle")}</Link>}
          onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching }} />
      </>}

      <ConfirmDialog destructive={false}
        open={Boolean(activeReconcile)}
        onClose={() => setActiveReconcile(null)}
        title={tx("Depolama eşitlemesi çalıştırılsın mı?")}
        consequence={{
          what: activeReconcile && tx("“{0}” için mevcut yedek dosyaları ve kopyalar taranır, kullanım güncellenir ve süresi geçmiş rezervasyonlar iptal edilir.", { "0": activeReconcile.tenantName }),
          who: tx("Yalnızca bu çalışma alanının kota hesabı etkilenir; yedekler değişmez."),
          reversible: tx("Evet. İşlem yalnızca sayıları günceller; istediğiniz zaman yeniden çalıştırabilirsiniz."),
        }}
        confirmLabel={tx("Uzlaştırmayı çalıştır")}
        pending={reconcile.isPending}
        error={reconcile.error}
        onConfirm={runReconcile}
      />

      <ConfirmDialog destructive={false}
        open={Boolean(activeRebuild)}
        name={activeRebuild?.tenantName ?? ''}
        onClose={() => setActiveRebuild(null)}
        title={tx("Depolama baştan hesaplansın mı?")}
        consequence={{
          what: activeRebuild && tx("“{0}” için kullanım kaydı baştan hesaplanır. Mevcut yedek kayıtları geçerli kota politikasına göre yeniden taranır.", { "0": activeRebuild.tenantName }),
          who: tx("Yalnızca bu çalışma alanının kota hesabı etkilenir; yedekler değişmez."),
          reversible: tx("Evet. Hesabı istediğiniz zaman yeniden çalıştırabilirsiniz."),
        }}
        confirmLabel={tx("Yeniden hesaplamayı çalıştır")}
        pending={rebuild.isPending}
        error={rebuild.error}
        onConfirm={runRebuild}
      />
    </div>
  )
}
