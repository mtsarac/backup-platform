import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { MoreHorizontal, RefreshCw, ShieldCheck } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { actionName } from '@/lib/accessible-name'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { ProgressBar } from '@/components/data/progress-bar'
import { CapacityPill } from '@/features/storage-connections/connection-parts'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { QuotaMeter } from '@/features/storage/quota-meter'
import { allocatedPercent } from '@/features/storage/format'
import { quotaStates, type CentralVolumeCapacity, type StorageUsageRow, type EntitlementStatus } from '@/features/storage/types'
import { platformPaths } from '@/features/platform/paths'
import { linkClass } from '@/components/ui/form-styles'
import { useStorageUsage, useReconcileUsage, useRebuildUsage } from '@/features/platform/storage/hooks'
import { formatBytes, formatDateTime } from '@/lib/format'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const subscriptionStatuses: readonly EntitlementStatus[] = ['Active', 'Suspended', 'Expired', 'NoSubscription']
const listConfig = {
  search: true,
  filters: { quotaState: quotaStates, subscriptionStatus: subscriptionStatuses },
  sort: { first: { tenant: 'asc', used: 'desc', quota: 'desc', state: 'asc' }, default: { key: 'tenant', dir: 'asc' } },
} as const

function CentralCapacitySection({ soldBytes, central }: { soldBytes: number; central?: CentralVolumeCapacity }) {
  useLanguage()
  const hasPhysical = Boolean(central?.configured && central.status !== 'CapacityUnavailable' && central.totalBytes !== null && central.totalBytes > 0)
  const percentUsed = hasPhysical && central ? (allocatedPercent(central.backupBytes ?? 0, 0, central.totalBytes) ?? 0) : 0
  const isCritical = central?.status === 'Critical'
  const isWarning = central?.status === 'Warning'
  const uploadsStopped = hasPhysical && central?.uploadsAccepted === false

  return (
    <Section
      title={<span className="flex flex-wrap items-center gap-2"><span>{tx("Merkezi depolama")}</span><CapacityPill status={central?.status} /></span>}
      description={tx("Satılan paket toplamı, depolanan yedekler ve merkezi diskteki fiziksel alan. Fiziksel boyuttan fazla paket satılabilir.")}
    >
      <div className="space-y-4">
        {uploadsStopped && (
          <ErrorNotice
            title={tx("Merkezi depolamaya yeni yüklemeler durduruldu")}
            what={tx("Sunucu ve veritabanının alanını korumak için yeni merkezi yüklemeler disk dolmadan önce reddediliyor. Diğer işlemler çalışmaya devam eder.")}
          />
        )}
        {hasPhysical && !uploadsStopped && (isWarning || isCritical) && (
          <Notice tone="warning" title={tx("Merkezi depolama alanı yüzde 80 doluluğu aştı")}>
            {tx("Depolanan yedekler toplam fiziksel alanın yüzde 80 doluluğunu aştı; boş alan güvenlik payına ulaştığında yeni merkezi yüklemeler otomatik olarak durdurulur.")}
          </Notice>
        )}
        {central && !hasPhysical && (
          <Notice tone={central.configured ? 'warning' : 'info'} title={tx("Kapasite bilgisi alınamadı")}>
            {central.configured
              ? tx("Merkezi depolama diski şu anda ölçülemiyor.")
              : tx("Merkezi depolama diski bu sunucuda yapılandırılmamış.")}
          </Notice>
        )}
        <Facts columns={3}>
          <Fact label={tx("Satılan alan")} hint={tx("Etkin sınırlı paketlerin toplamı.")}>
            <span className="text-lg font-semibold tabular-nums text-foreground">{formatBytes(soldBytes)}</span>
          </Fact>
          <Fact
            label={tx("Depolanan yedekler")}
            hint={hasPhysical && central?.totalBytes != null ? tx("Toplam fiziksel alan: {0}", { "0": formatBytes(central.totalBytes) }) : undefined}
          >
            <span className="text-lg font-semibold tabular-nums text-foreground">
              {central?.backupBytes != null ? formatBytes(central.backupBytes) : '-'}
            </span>
          </Fact>
          <Fact
            label={tx("Boş alan")}
            hint={hasPhysical && central?.reservedFreeBytes != null ? tx("Korunan güvenlik payı: {0}", { "0": formatBytes(central.reservedFreeBytes) }) : undefined}
          >
            <span className="text-lg font-semibold tabular-nums text-foreground">
              {hasPhysical && central?.freeBytes != null ? formatBytes(central.freeBytes) : '-'}
            </span>
          </Fact>
        </Facts>
        {hasPhysical && (
          <div className="space-y-1">
            <div className="flex justify-between text-xs text-muted-foreground">
              <span>{tx("Doluluk oranı")}</span>
              <span>{percentUsed}%</span>
            </div>
            <ProgressBar
              label={tx("Doluluk oranı")}
              value={percentUsed}
              tone={uploadsStopped || isCritical ? 'error' : isWarning ? 'warning' : 'primary'}
            />
          </div>
        )}
      </div>
    </Section>
  )
}

export function PlatformStoragePage() {
  useLanguage()
  const large = useLargeScreen()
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
    {
      key: 'technical',
      header: tx('Teknik ayrıntılar'),
      selfLabeled: true,
      wrap: true,
      render: (row) => <TechnicalDetails items={[
        { label: tx("Çalışma alanı kimliği"), value: row.tenantId },
        { label: tx("Plan"), value: row.plan?.name ?? tx("Abonelik yok") },
        { label: tx("Abonelik"), value: row.subscriptionStatus },
        { label: tx("Politika kimliği"), value: row.policy.policyId },
        { label: tx("Politika anahtarı"), value: row.policy.key },
        { label: tx("Politika sürümü"), value: String(row.policy.version) },
        { label: tx("Hesaplama modu"), value: row.accountingMode },
        { label: tx("Uygulama modu"), value: row.enforcementMode },
        { label: tx("Uyarı eşiği (%)"), value: String(row.warningThreshold) },
        { label: tx("Kritik eşik (%)"), value: String(row.criticalThreshold) },
        { label: tx("Kullanılan (bayt)"), value: row.usedBytes === null ? '-' : String(row.usedBytes) },
        { label: tx("Ayrılmış (bayt)"), value: row.reservedBytes === null ? '-' : String(row.reservedBytes) },
        { label: tx("Limit (bayt)"), value: row.limitBytes === null ? '-' : String(row.limitBytes) },
        { label: tx("Kalan (bayt)"), value: row.remainingBytes === null ? '-' : String(row.remainingBytes) },
        { label: tx("Red kodu"), value: row.denialCode ?? '-' },
        { label: tx("Son hesaplama"), value: formatDateTime(row.calculatedAt, tx('Henüz hesaplanmadı')) },
      ]} />,
    },
    ...(large ? [{
      key: 'actions',
      card: 'actions' as const,
      header: tx('İşlemler'),
      render: (row: StorageUsageRow) => (
        <DropdownMenu>
          <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), row.tenantName)} />}>
            <MoreHorizontal aria-hidden="true" className="size-4" />
          </DropdownMenuTrigger>
          <DropdownMenuContent>
            <DropdownMenuItem onClick={() => { reconcile.reset(); setActiveReconcile(row) }}>{tx("Kullanımı doğrula")}</DropdownMenuItem>
            <DropdownMenuItem onClick={() => { rebuild.reset(); setActiveRebuild(row) }}>{tx("Baştan hesapla")}</DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      ),
    }] : []),
  ]

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap justify-end gap-2">
        <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw aria-hidden="true" className={`size-4 ${query.isFetching ? 'animate-spin motion-reduce:animate-none' : ''}`} />{tx("Yenile")}</Button>
        <Link to={platformPaths.quotaPolicies} className={buttonVariants({ variant: 'outline' })}><ShieldCheck aria-hidden="true" className="size-4" />{tx("Kota politikaları")}</Link>
      </div>
      {statusMessage && <Notice tone="success">{statusMessage}</Notice>}
      {data && (data.soldBytes !== undefined || data.centralCapacity !== undefined) && (
        <CentralCapacitySection soldBytes={data.soldBytes ?? 0} central={data.centralCapacity} />
      )}
      <ListToolbar state={state} label={tx("Depolama kullanım filtreleri")} total={data?.totalCount} search={{ label: tx("Tenant ara"), placeholder: tx("Tenant adı...") }}>
        <Field label={tx("Kota durumu")}>{(control) =>
          <Select value={quotaState || 'all'} onValueChange={(value) => state.setFilter('quotaState', value === 'all' ? '' : String(value))}>
            <SelectTrigger {...control}><SelectValue>{(value: string) => quotaNames[value]}</SelectValue></SelectTrigger>
            <SelectContent>{Object.entries(quotaNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
          </Select>}
        </Field>
        <Field label={tx("Abonelik")}>{(control) =>
          <Select value={subscriptionStatus || 'all'} onValueChange={(value) => state.setFilter('subscriptionStatus', value === 'all' ? '' : String(value))}>
            <SelectTrigger {...control}><SelectValue>{(value: string) => subscriptionNames[value]}</SelectValue></SelectTrigger>
            <SelectContent>{Object.entries(subscriptionNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
          </Select>}
        </Field>
      </ListToolbar>

      {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : <>
        <p className="text-sm text-muted-foreground">{tx("Gösterilen kullanım, kullanılan ve ayrılmış alanın toplamıdır. Doğrulama ve baştan hesaplama yalnızca kullanım kayıtlarını günceller; yedek dosyalarını silmez.")}</p>
        <DataTable caption={tx("Depolama kullanımı")} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(row) => row.tenantId}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : tx("Kriterlere uygun tenant kullanımı bulunamadı.")}
          emptyAction={<Link className={buttonVariants()} to={platformPaths.tenants}>{tx("Çalışma alanlarını görüntüle")}</Link>}
          onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching }} />
      </>}

      <ConfirmDialog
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

      <ConfirmDialog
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
