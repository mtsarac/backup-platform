import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { PageHeader } from '@/components/ui/page-header'
import { platformCrumb } from '@/features/platform/crumbs'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { usePlans, useSetPlanEnabled } from '@/features/platform/plans/hooks'
import { CreatePlanDialog, EditPlanDialog } from '@/features/platform/plans/plan-form-dialog'
import { formatGb } from '@/features/platform/plans/storage'
import { TechnicalDetails } from '@/components/ui/technical-details'
import type { Plan } from '@/features/platform/plans/types'
import { formatDateTime } from '@/lib/format'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { actionName } from '@/lib/accessible-name'

const planListConfig = {
  search: true,
  filters: { enabled: ['true', 'false'] },
  sort: { first: { name: 'asc', enabled: 'asc', storageLimitBytes: 'asc', tenantCount: 'asc', createdAt: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const

export function PlatformPlansPage() {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(planListConfig)
  const query = usePlans(toServerQuery(state))
  const setEnabled = useSetPlanEnabled()
  const [creating, setCreating] = useState(false)
  const [editing, setEditing] = useState<Plan | null>(null)
  const [toggling, setToggling] = useState<Plan | null>(null)
  const data = query.data
  const columns: Column<Plan>[] = [
    { key: 'name', sortable: true, header: tx('Plan'), wrap: true, render: (plan) => <span className="font-medium">{plan.name}</span> },
    { key: 'enabled', sortable: true, card: 'status', header: tx('Durum'), render: (plan) => <StatusBadge domain="general" status={plan.enabled ? 'Active' : 'Disabled'} /> },
    { key: 'storageLimitBytes', sortable: true, header: tx('Depolama limiti'), render: (plan) => formatGb(plan.storageLimitBytes) },
    { key: 'tenantCount', sortable: true, header: tx('Çalışma alanı sayısı'), render: (plan) => plan.tenantCount },
    { key: 'createdAt', sortable: true, header: tx('Oluşturulma'), render: (plan) => formatDateTime(plan.createdAt) },
    { key: 'technical', header: tx('Teknik ayrıntılar'), selfLabeled: true, wrap: true, render: (plan) => <TechnicalDetails items={[
      { label: tx("Plan kimliği"), value: plan.planId },
      { label: tx("Limit (bayt)"), value: plan.storageLimitBytes === null ? '-' : String(plan.storageLimitBytes) },
      { label: tx("Politika referansı"), value: plan.quotaPolicyReference ?? '-' },
      { label: tx("Politika sürümü"), value: String(plan.policyConfigurationVersion) },
      { label: tx("Sistem anahtarı"), value: plan.systemKey ?? '-' },
      { label: tx("Oluşturulma zamanı"), value: formatDateTime(plan.createdAt) },
      { label: tx("Güncellendi"), value: formatDateTime(plan.updatedAt) },
    ]} /> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), wrap: true, render: (plan: Plan) => plan.isSystem
      ? <span className="text-sm text-muted-foreground">{tx("Sistem planı; salt okunur.")}</span>
      : <DropdownMenu>
        <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), plan.name)} />}>
          <MoreHorizontal aria-hidden="true" className="size-4" />
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          <DropdownMenuItem onClick={() => setEditing(plan)}>{tx("Düzenle")}</DropdownMenuItem>
          <DropdownMenuItem onClick={() => { setEnabled.reset(); setToggling(plan) }}>{plan.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')}</DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu> }] : []),
  ]
  const empty = data?.totalCount === 0 && !state.filtering
  const statusNames: Record<string, string> = { all: tx('Tümü'), true: tx('Etkin'), false: tx('Devre dışı') }
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx("Plans")} description={tx("Depolama planlarını yönetin. 1 GB = 1.000.000.000 bayt (ondalık).")} actions={large && !empty && <Button onClick={() => setCreating(true)}>{tx("Yeni plan")}</Button>} />
    <ListToolbar state={state} label={tx('Plan filtreleri')} total={data?.totalCount} search={{ label: tx('Plan ara'), placeholder: tx('Plan adı') }}>
      <Field label={tx("Durum")}>{(control) =>
        <Select value={state.filters.enabled || 'all'} onValueChange={(value) => state.setFilter('enabled', value === 'all' ? '' : String(value))}>
          <SelectTrigger {...control}><SelectValue>{(value: string) => statusNames[value]}</SelectValue></SelectTrigger>
          <SelectContent>{Object.entries(statusNames).map(([value, name]) => <SelectItem key={value} value={value}>{name}</SelectItem>)}</SelectContent>
        </Select>}
      </Field>
    </ListToolbar>
    {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable rows={data?.items ?? []} columns={columns} keyExtractor={(plan) => plan.planId} caption={tx("Planlar")} sort={sortProps(state)} isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
        emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Filtreye uygun plan bulunamadı.') : tx('Henüz plan yok.')}
        emptyAction={large && empty ? <Button onClick={() => setCreating(true)}>{tx("Yeni plan")}</Button> : undefined}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching }} />}
    {creating && <CreatePlanDialog onClose={() => setCreating(false)} />}
    {editing && <EditPlanDialog plan={editing} onClose={() => setEditing(null)} />}
    <ConfirmDialog open={Boolean(toggling)} onClose={() => setToggling(null)} pending={setEnabled.isPending}
      title={toggling?.enabled ? tx('Plan devre dışı bırakılsın mı?') : tx('Plan etkinleştirilsin mi?')}
      consequence={{
        what: toggling && (toggling.enabled ? tx("“{0}” yeni atamalarda seçilemez.", { "0": toggling.name }) : tx("“{0}” yeni atamalarda yeniden seçilebilir olur.", { "0": toggling.name })),
        who: tx("Bu planı kullanan mevcut abonelikler etkilenmez; başka bir plana taşınmaz."),
        reversible: tx("Evet. Planı istediğiniz zaman yeniden etkinleştirebilir veya devre dışı bırakabilirsiniz."),
      }}
      confirmLabel={toggling?.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')} error={setEnabled.error}
      onConfirm={() => { if (toggling) setEnabled.mutate({ planId: toggling.planId, enabled: !toggling.enabled }, { onSuccess: () => setToggling(null) }) }} />
  </div>
}
