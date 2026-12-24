import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Plus } from 'lucide-react'
import { Link, useNavigate } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { useCreateTenant, usePlatformTenants } from '@/features/platform/hooks'
import { useAuth } from '@/features/auth/use-auth'
import { AssignPlanDialog } from '@/features/platform/plans/assign-plan-dialog'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { platformPaths } from '@/features/platform/paths'
import { FormDialog } from '@/components/ui/form-dialog'
import { linkClass } from '@/components/ui/form-styles'
import { TextInput } from '@/components/ui/text-input'
import type { PlatformTenant } from '@/features/platform/types'
import { ApiError, isForbidden } from '@/lib/api/client'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

function CreateTenantDialog({ onClose, onCreated }: { onClose: () => void; onCreated: (name: string) => void }) {
  useLanguage()
  const [name, setName] = useState('')
  const create = useCreateTenant()
  const nameInvalid = create.error instanceof ApiError && create.error.field === 'name'
  return <FormDialog title={tx("Yeni tenant")} description={tx("Tenant, müşteriye ait yalıtılmış çalışma alanıdır. Üyeleri ve abonelik planını oluşturduktan sonra tenant detayından yönetirsiniz.")}
    submitLabel={tx("Tenant oluştur")} pendingLabel={tx("Oluşturuluyor…")} pending={create.isPending} disabled={!name.trim()}
    error={create.error} onClose={onClose}
    onSubmit={() => create.mutate(name.trim(), { onSuccess: (tenant) => { onCreated(tenant.name); onClose() } })}>
    <Field label={tx("Tenant adı")} required>{(control) => <TextInput {...control}  value={name} maxLength={200} required aria-invalid={nameInvalid} onChange={(event) => setName(event.target.value)} />}</Field>
  </FormDialog>
}

const tenantListConfig = {
  search: true,
  filters: { enrollmentEnabled: ['true', 'false'], stoppedDeletions: ['true'] },
  sort: { first: { name: 'asc', memberCount: 'asc', agentCount: 'asc', enrollmentEnabled: 'asc' }, default: { key: 'name', dir: 'asc' } },
} as const

export function PlatformTenantsPage() {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(tenantListConfig)
  const query = usePlatformTenants(toServerQuery(state))
  const [creating, setCreating] = useState(false)
  const [created, setCreated] = useState('')
  const [planTenant, setPlanTenant] = useState<PlatformTenant | null>(null)
  const { user } = useAuth()
  const canAssignPlan = large && user?.role === 'PlatformAdmin'
  const navigate = useNavigate()
  const data = query.data
  const columns: Column<PlatformTenant>[] = [
    { key: 'name', sortable: true, card: 'title', header: tx('Çalışma alanı'), wrap: true, render: (tenant) => <Link className={`${linkClass} inline-flex items-center font-semibold`} to={platformPaths.tenant(tenant.tenantId)}>{tenant.name}</Link> },
    { key: 'memberCount', sortable: true, hideBelowWide: true, header: tx('Kişiler'), render: (tenant) => tenant.memberCount },
    { key: 'agentCount', sortable: true, hideBelowWide: true, header: tx('Yedekleme bilgisayarları'), render: (tenant) => tenant.agentCount },
    { key: 'plan', header: tx('Plan'), render: (tenant) => tenant.planName ? <span className="font-medium">{tenant.planName}</span> : <StatusBadge variant="neutral">{tx('Plan yok')}</StatusBadge> },
    { key: 'enrollmentEnabled', sortable: true, card: 'status', header: tx('Bilgisayar kaydı'), render: (tenant) => <StatusBadge variant={tenant.enrollmentEnabled ? 'success' : 'neutral'}>{tenant.enrollmentEnabled ? tx('Kayıt açık') : tx('Kayıt kapalı')}</StatusBadge> },
  ]
  const empty = data?.totalCount === 0 && !state.filtering
  const newTenant = large ? <Button onClick={() => { setCreated(''); setCreating(true) }}><Plus aria-hidden="true" />{tx("Yeni tenant")}</Button> : null
  const emptyMessage = data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Aramaya uygun tenant bulunamadı.') : tx('Henüz tenant yok.')
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Tenant ara'), placeholder: tx('Tenant adı') },
    facets: [{ key: 'enrollmentEnabled', label: tx('Bilgisayar kaydı'), value: state.filters.enrollmentEnabled, options: [{ value: '', label: tx('Tümü') }, { value: 'true', label: tx('Kayıt açık') }, { value: 'false', label: tx('Kayıt kapalı') }], onChange: (value: string) => state.setFilter('enrollmentEnabled', value) },
      { key: 'stoppedDeletions', label: tx('Duran silmeler'), value: state.filters.stoppedDeletions, options: [{ value: '', label: tx('Tümü') }, { value: 'true', label: tx('Var') }], onChange: (value: string) => state.setFilter('stoppedDeletions', value) }],
    onClear: state.filtering ? state.clear : undefined,
  }
  return <div className="space-y-6">
    <PageHeader title={tx("Çalışma alanları")} description={tx("Çalışma alanlarının kişilerini, bilgisayarlarını ve kayıt durumunu inceleyin.")} actions={!empty && newTenant} />
    {created && <Notice tone="success">{tx("“{0}” çalışma alanı oluşturuldu.", { "0": created })}</Notice>}
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={tx('Çalışma alanları')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(tenant) => tenant.tenantId}
          rowActions={(tenant) => <>
            {canAssignPlan && <DropdownMenuItem onClick={() => setPlanTenant(tenant)}>{tenant.planId ? tx('Planı değiştir') : tx('Plan ata')}</DropdownMenuItem>}
            <DropdownMenuItem onClick={() => navigate(`/tenants/${encodeURIComponent(tenant.tenantId)}`)}>{tx('Yönet')}</DropdownMenuItem>
          </>}
          rowActionsLabel={(tenant) => tenant.name}
          toolbar={toolbar}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={emptyMessage} emptyAction={empty ? newTenant : undefined} onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching }} />}
    {creating && <CreateTenantDialog onClose={() => setCreating(false)} onCreated={setCreated} />}
    {planTenant && canAssignPlan && <AssignPlanDialog tenantId={planTenant.tenantId}
      replacing={planTenant.planId && planTenant.planName ? { planId: planTenant.planId, planName: planTenant.planName } : null}
      onClose={() => setPlanTenant(null)} />}
  </div>
}
