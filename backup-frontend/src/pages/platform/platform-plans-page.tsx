import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { runDesktopAction } from '@/lib/desktop-only'
import { PageHeader } from '@/components/ui/page-header'
import { toServerQuery } from '@/features/lists/server-list-query'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { usePlans, useSetPlanEnabled } from '@/features/platform/plans/hooks'
import { CreatePlanDialog, EditPlanDialog } from '@/features/platform/plans/plan-form-dialog'
import { PlanWorkspacesDialog } from '@/features/platform/plans/plan-workspaces-dialog'
import { formatGb } from '@/features/platform/plans/storage'
import type { Plan } from '@/features/platform/plans/types'
import { formatDateTime } from '@/lib/format'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const planListConfig = {
  search: true,
  filters: { enabled: ['true', 'false'] },
  sort: { first: { name: 'asc', enabled: 'asc', storageLimitBytes: 'asc', tenantCount: 'asc', createdAt: 'desc' }, default: { key: 'storageLimitBytes', dir: 'asc' } },
} as const

function planDetails(plan: Plan) {
  return [
    { label: tx("Plan kimliği"), value: plan.planId },
    { label: tx("Limit (bayt)"), value: plan.storageLimitBytes === null ? '-' : String(plan.storageLimitBytes) },
    { label: tx("Politika referansı"), value: plan.quotaPolicyReference ?? '-' },
    { label: tx("Politika sürümü"), value: String(plan.policyConfigurationVersion) },
    { label: tx("Sistem anahtarı"), value: plan.systemKey ?? '-' },
    { label: tx("Oluşturulma zamanı"), value: formatDateTime(plan.createdAt) },
    { label: tx("Güncellendi"), value: formatDateTime(plan.updatedAt) },
  ]
}

export function PlatformPlansPage() {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(planListConfig)
  const query = usePlans({ ...toServerQuery(state), sort: state.sort.key, dir: state.sort.dir })
  const setEnabled = useSetPlanEnabled()
  const [creating, setCreating] = useState(false)
  const [editing, setEditing] = useState<Plan | null>(null)
  const [toggling, setToggling] = useState<Plan | null>(null)
  const [workspacesPlan, setWorkspacesPlan] = useState<Plan | null>(null)
  const [selected, setSelected] = useState<string[]>([])
  const [bulk, setBulk] = useState<boolean | null>(null)
  const data = query.data
  useEffect(() => { setSelected([]) }, [state.page, state.search, state.filters.enabled])
  const statusNames: Record<string, string> = { all: tx('Tümü'), true: tx('Etkin'), false: tx('Devre dışı') }
  const columns: Column<Plan>[] = [
    { key: 'name', sortable: true, header: tx('Plan'), wrap: true, render: (plan) => <span className="font-medium">{plan.name}</span> },
    { key: 'enabled', sortable: true, card: 'status', header: tx('Durum'), render: (plan) => <StatusBadge domain="general" status={plan.enabled ? 'Active' : 'Disabled'} /> },
    { key: 'storageLimitBytes', sortable: true, numeric: true, header: tx('Depolama limiti'), render: (plan) => formatGb(plan.storageLimitBytes) },
    { key: 'tenantCount', sortable: true, numeric: true, header: tx('Çalışma alanı sayısı'), render: (plan) => plan.tenantCount },
    { key: 'createdAt', sortable: true, header: tx('Oluşturulma'), render: (plan) => formatDateTime(plan.createdAt) },
  ]
  const enabledFacet: DataTableFacet = {
    key: 'enabled', label: tx('Durum'), value: state.filters.enabled,
    onChange: value => state.setFilter('enabled', value === 'all' ? '' : value),
    options: Object.entries(statusNames).map(([value, label]) => ({ value, label, ...(value === 'all' && data ? { count: data.totalCount } : {}) })),
  }
  const empty = data?.totalCount === 0 && !state.filtering
  const selectedPlans = (data?.items ?? []).filter(plan => selected.includes(plan.planId))
  const confirmBulk = () => {
    if (bulk === null) return
    const targets = selectedPlans.filter(plan => !plan.isSystem && plan.enabled !== bulk)
    void runDesktopAction(async () => {
      await Promise.all(targets.map(plan => setEnabled.mutateAsync({ planId: plan.planId, enabled: bulk })))
      setSelected([])
      setBulk(null)
    }).catch(() => undefined)
  }
  return <div className="space-y-6">
    <PageHeader title={tx("Plans")} description={tx("Depolama planlarını yönetin. 1 GB = 1.000.000.000 bayt (ondalık).")} actions={large && !empty && <Button onClick={() => setCreating(true)}>{tx("Yeni plan")}</Button>} />
    {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : <DataTable
      rows={data?.items ?? []}
      columns={columns}
      keyExtractor={(plan) => plan.planId}
      caption={tx("Planlar")}
      sort={sortProps(state)}
      isPending={query.isPending}
      isFetching={query.isFetching}
      error={query.error}
      onRetry={() => void query.refetch()}
      filtering={state.filtering}
      emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : tx('Henüz plan yok.')}
      noResultsMessage={tx('Filtreye uygun plan bulunamadı.')}
      emptyAction={large && empty ? <Button onClick={() => setCreating(true)}>{tx("Yeni plan")}</Button> : undefined}
      onClearFilters={state.filtering ? state.clear : undefined}
      toolbar={{
        search: { value: state.search, onChange: state.setSearch, label: tx('Plan ara'), placeholder: tx('Plan adı') },
        facets: [enabledFacet],
        onClear: state.clear,
      }}
      pagination={{ page: state.page, pageSize: state.pageSize, totalCount: data?.totalCount ?? 0, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching }}
      selection={{ selected, onChange: setSelected, selectable: plan => !plan.isSystem, actions: <>
        <Button type="button" size="sm" variant="outline" onClick={() => setBulk(true)}>{tx('Etkinleştir')}</Button>
        <Button type="button" size="sm" variant="outline" onClick={() => setBulk(false)}>{tx('Devre dışı bırak')}</Button>
      </> }}
      details={planDetails}
      rowActionsLabel={(plan) => plan.name}
      rowActions={(plan) => <>
        <DropdownMenuItem onClick={() => setWorkspacesPlan(plan)}>{tx("Çalışma alanları")}</DropdownMenuItem>
        {plan.isSystem ? <DropdownMenuItem disabled>{tx("Sistem planı; salt okunur.")}</DropdownMenuItem> : <>
          <DropdownMenuItem onClick={() => setEditing(plan)}>{tx("Düzenle")}</DropdownMenuItem>
          <DropdownMenuItem onClick={() => { setEnabled.reset(); setToggling(plan) }}>{plan.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')}</DropdownMenuItem>
        </>}
      </>}
    />}
    {creating && <CreatePlanDialog onClose={() => setCreating(false)} />}
    {editing && <EditPlanDialog plan={editing} onClose={() => setEditing(null)} />}
    {workspacesPlan && <PlanWorkspacesDialog plan={workspacesPlan} onClose={() => setWorkspacesPlan(null)} />}
    <ConfirmDialog destructive={false} open={Boolean(toggling)} onClose={() => setToggling(null)} pending={setEnabled.isPending}
      title={toggling?.enabled ? tx('Plan devre dışı bırakılsın mı?') : tx('Plan etkinleştirilsin mi?')}
      consequence={{
        what: toggling && (toggling.enabled ? tx("“{0}” yeni atamalarda seçilemez.", { "0": toggling.name }) : tx("“{0}” yeni atamalarda yeniden seçilebilir olur.", { "0": toggling.name })),
        who: tx("Bu planı kullanan mevcut abonelikler etkilenmez; başka bir plana taşınmaz."),
        reversible: tx("Evet. Planı istediğiniz zaman yeniden etkinleştirebilir veya devre dışı bırakabilirsiniz."),
      }}
      confirmLabel={toggling?.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')} error={setEnabled.error}
      onConfirm={() => { if (toggling) setEnabled.mutate({ planId: toggling.planId, enabled: !toggling.enabled }, { onSuccess: () => setToggling(null) }) }} />
    <ConfirmDialog destructive={false} open={bulk !== null} onClose={() => setBulk(null)} pending={setEnabled.isPending}
      title={bulk ? tx('Seçilen planlar etkinleştirilsin mi?') : tx('Seçilen planlar devre dışı bırakılsın mı?')}
      consequence={{
        what: tx('{0} plan seçildi.', { '0': selectedPlans.filter(plan => !plan.isSystem && plan.enabled !== bulk).length }),
        who: tx("Bu planları kullanan mevcut abonelikler etkilenmez; başka bir plana taşınmaz."),
        reversible: tx("Evet. Planları istediğiniz zaman yeniden etkinleştirebilir veya devre dışı bırakabilirsiniz."),
      }}
      confirmLabel={bulk ? tx('Etkinleştir') : tx('Devre dışı bırak')} error={setEnabled.error}
      onConfirm={confirmBulk} />
  </div>
}
