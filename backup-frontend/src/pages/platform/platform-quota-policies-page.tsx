import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal, Plus, RefreshCw } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { actionName } from '@/lib/accessible-name'
import { PageHeader } from '@/components/ui/page-header'
import { Notice } from '@/components/ui/notice'
import { platformCrumb } from '@/features/platform/crumbs'
import { compareDate, compareNumber, compareText } from '@/features/lists/compare'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { accountingModeLabels, enforcementModeLabels, scopeLabels } from '@/features/storage/labels'
import type { QuotaPolicy } from '@/features/storage/types'
import { useQuotaPolicies } from '@/features/platform/storage/hooks'
import { QuotaPolicyDialog } from '@/features/platform/storage/quota-policy-dialog'
import { formatDateTime } from '@/lib/format'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const listConfig = {
  search: true,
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
    comparators, tieBreak: (a, b) => compareText(a.name, b.name) || compareText(a.policyId, b.policyId), pageSize: state.pageSize,
  })
  const columns: Column<QuotaPolicy>[] = [
    { key: 'name', header: tx('Politika'), sortable: true, wrap: true, render: (policy) => <div className="space-y-1"><span className="font-semibold">{policy.name}</span>{policy.isDefault && <div><Badge tone="accent">{tx("Varsayılan")}</Badge></div>}</div> },
    { key: 'status', card: 'status', header: tx('Durum'), sortable: true, render: (policy) => <StatusBadge domain="general" status={policy.enabled ? 'Active' : 'Disabled'} /> },
    { key: 'enforcement', header: tx('Sınıra ulaşınca'), sortable: true, wrap: true, render: (policy) => enforcementModeLabels[policy.enforcementMode] },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: policy => formatDateTime(policy.createdAt) },
    { key: 'technical', header: tx('Teknik ayrıntılar'), selfLabeled: true, wrap: true, render: (policy) => <TechnicalDetails items={[
      { label: tx("Politika kimliği"), value: policy.policyId },
      { label: tx("Politika anahtarı"), value: policy.key },
      { label: tx("Politika sürümü"), value: String(policy.version) },
      { label: tx("Hesaplama modu"), value: accountingModeLabels[policy.accountingMode] },
      { label: tx("Uyarı eşiği (%)"), value: String(policy.warningThresholdPercent) },
      { label: tx("Kritik eşik (%)"), value: String(policy.criticalThresholdPercent) },
      { label: tx("Kapsam"), value: scopeLabels(policy.includedStorageScopes).join('; ') },
      { label: tx("Oluşturulma zamanı"), value: formatDateTime(policy.createdAt) },
      { label: tx("Güncellendi"), value: formatDateTime(policy.updatedAt) },
    ]} /> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (policy: QuotaPolicy) => <DropdownMenu>
      <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), policy.name)} />}>
        <MoreHorizontal aria-hidden="true" className="size-4" />
      </DropdownMenuTrigger>
      <DropdownMenuContent>
        <DropdownMenuItem onClick={() => setEditingPolicy(policy)}>{tx("Düzenle")}</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu> }] : []),
  ]
  const empty = !query.isPending && !query.error && policies.length === 0 && !state.filtering
  const newPolicy = <Button onClick={() => setIsCreating(true)}><Plus aria-hidden="true" className="size-4" />{tx("Yeni politika")}</Button>
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx("Kota politikaları")} description={tx("Tenant'ların depolama hesaplama yöntemlerini, eşiklerini ve engelleme kurallarını yönetin.")} actions={<>
      <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}><RefreshCw aria-hidden="true" className={`size-4 ${query.isFetching ? 'animate-spin motion-reduce:animate-none' : ''}`} />{tx("Yenile")}</Button>
      {large && !empty && newPolicy}
    </>} />
    <Notice tone="info" title={tx("Sonlu paketlerde kapsam ve uygulama modu limiti gevşetmez")}>{tx("Sonlu paketi olan çalışma alanlarında tüm depolama hedefleri sayılır ve limit her zaman engelleyicidir. Bu politika ayarları yalnızca sınırsız paketlerin kullanım hesabını belirler.")}</Notice>
    {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : <>
      {policies.length > 0 && <ListToolbar state={state} label={tx('Kota politikaları')} total={list.total} search={{ label: tx('Politika ara'), placeholder: tx('Politika adı veya anahtarı') }} />}
      <DataTable caption={tx("Kota politikaları")} rows={list.rows} columns={columns} sort={sortProps(state)} keyExtractor={(policy) => policy.policyId}
        isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
        emptyMessage={policies.length === 0 ? tx("Tanımlı kota politikası bulunamadı.") : tx("Aramayla eşleşen kayıt yok.")}
        emptyAction={large && empty ? newPolicy : undefined}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={query.data && { page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage }} />
    </>}
    {isCreating && <QuotaPolicyDialog onClose={() => setIsCreating(false)} />}
    {editingPolicy && <QuotaPolicyDialog policy={editingPolicy} onClose={() => setEditingPolicy(null)} />}
  </div>
}
