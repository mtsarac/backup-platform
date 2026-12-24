import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Plus, RefreshCw } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { PageHeader } from '@/components/ui/page-header'
import { Notice } from '@/components/ui/notice'
import { compareDate, compareNumber, compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { accountingModeLabels, enforcementModeLabels, scopeLabels } from '@/features/storage/labels'
import type { QuotaPolicy } from '@/features/storage/types'
import { useQuotaPolicies } from '@/features/platform/storage/hooks'
import { QuotaPolicyDialog } from '@/features/platform/storage/quota-policy-dialog'
import { formatDateTime, formatNumber } from '@/lib/format'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const listConfig = {
  search: true,
  filters: { enabled: ['true', 'false'] },
  sort: { first: { name: 'asc', status: 'asc', enforcement: 'asc', created: 'desc' }, default: { key: 'created', dir: 'desc' } },
} as const
const comparators = {
  name: (a: QuotaPolicy, b: QuotaPolicy) => compareText(a.name, b.name),
  status: (a: QuotaPolicy, b: QuotaPolicy) => compareNumber(Number(b.enabled), Number(a.enabled)),
  enforcement: (a: QuotaPolicy, b: QuotaPolicy) => compareText(enforcementModeLabels[a.enforcementMode], enforcementModeLabels[b.enforcementMode]),
  created: (a: QuotaPolicy, b: QuotaPolicy) => compareDate(a.createdAt, b.createdAt),
}

export function PlatformQuotaPoliciesPage() {
  useLanguage()
  const large = useLargeScreen()
  const query = useQuotaPolicies()
  const [editingPolicy, setEditingPolicy] = useState<QuotaPolicy | null>(null)
  const [isCreating, setIsCreating] = useState(false)
  const policies = query.data?.items ?? []
  const state = useListState(listConfig)
  const list = useClientList(policies, state, {
    searchText: policy => `${policy.name} ${policy.key}`,
    filters: { enabled: (policy, value) => String(policy.enabled) === value },
    comparators, tieBreak: (a, b) => compareText(a.name, b.name) || compareText(a.policyId, b.policyId), pageSize: state.pageSize,
  })
  const columns: Column<QuotaPolicy>[] = [
    { key: 'name', header: tx('Politika'), sortable: true, wrap: true, render: (policy) => <div className="space-y-1"><span className="font-semibold">{policy.name}</span>{policy.isDefault && <div><Badge tone="accent">{tx("Varsayılan")}</Badge></div>}</div> },
    { key: 'status', card: 'status', header: tx('Durum'), sortable: true, render: (policy) => <StatusBadge domain="general" status={policy.enabled ? 'Active' : 'Disabled'} /> },
    { key: 'enforcement', header: tx('Sınıra ulaşınca'), sortable: true, wrap: true, render: (policy) => enforcementModeLabels[policy.enforcementMode] },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: policy => formatDateTime(policy.createdAt) },
  ]
  const rowActions = (policy: QuotaPolicy) => <DropdownMenuItem onClick={() => setEditingPolicy(policy)}>{tx("Düzenle")}</DropdownMenuItem>
  const details = (policy: QuotaPolicy) => [
    { label: tx("Politika kimliği"), value: policy.policyId },
    { label: tx("Politika anahtarı"), value: policy.key },
    { label: tx("Politika sürümü"), value: String(policy.version) },
    { label: tx("Hesaplama modu"), value: accountingModeLabels[policy.accountingMode] },
    { label: tx("Uyarı eşiği (%)"), value: formatNumber(policy.warningThresholdPercent) },
    { label: tx("Kritik eşik (%)"), value: formatNumber(policy.criticalThresholdPercent) },
    { label: tx("Kapsam"), value: scopeLabels(policy.includedStorageScopes).join('; ') },
    { label: tx("Oluşturulma zamanı"), value: formatDateTime(policy.createdAt) },
    { label: tx("Güncellendi"), value: formatDateTime(policy.updatedAt) },
  ]
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Politika ara'), placeholder: tx('Politika adı veya anahtarı') },
    facets: [{ key: 'enabled', label: tx('Durum'), value: state.filters.enabled, options: [{ value: '', label: tx('Tümü') }, { value: 'true', label: tx('Etkin') }, { value: 'false', label: tx('Devre dışı') }], onChange: (value: string) => state.setFilter('enabled', value) }],
    onClear: state.filtering ? state.clear : undefined,
  }
  const empty = !query.isPending && !query.error && policies.length === 0 && !state.filtering
  const newPolicy = <Button onClick={() => setIsCreating(true)}><Plus aria-hidden="true" className="size-4" />{tx("Yeni politika")}</Button>
  return <div className="space-y-6">
    <PageHeader title={tx("Kota politikaları")} description={tx("Tenant'ların depolama hesaplama yöntemlerini, eşiklerini ve engelleme kurallarını yönetin.")} actions={<>
      <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw aria-hidden="true" className={`size-4 ${query.isFetching ? 'animate-spin motion-reduce:animate-none' : ''}`} />{tx("Yenile")}</Button>
      {large && !empty && newPolicy}
    </>} />
    <Notice tone="info" title={tx("Sonlu paketlerde kapsam ve uygulama modu limiti gevşetmez")}>{tx("Sonlu paketi olan çalışma alanlarında tüm depolama hedefleri sayılır ve limit her zaman engelleyicidir. Bu politika ayarları yalnızca sınırsız paketlerin kullanım hesabını belirler.")}</Notice>
    {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : <>
      <DataTable caption={tx("Kota politikaları")} rows={list.rows} columns={columns} sort={sortProps(state)} keyExtractor={(policy) => policy.policyId}
        toolbar={policies.length > 0 || state.filtering ? toolbar : undefined} rowActions={rowActions} rowActionsLabel={(policy) => policy.name} details={details}
        isPending={query.isPending} isFetching={query.isFetching} error={query.error} onRetry={() => void query.refetch()}
        emptyMessage={policies.length === 0 ? tx("Tanımlı kota politikası bulunamadı.") : tx("Aramayla eşleşen kayıt yok.")}
        emptyAction={large && empty ? newPolicy : undefined}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={query.data && { page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize }} />
    </>}
    {isCreating && <QuotaPolicyDialog onClose={() => setIsCreating(false)} />}
    {editingPolicy && <QuotaPolicyDialog policy={editingPolicy} onClose={() => setEditingPolicy(null)} />}
  </div>
}
