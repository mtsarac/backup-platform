import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { Column } from '@/components/data/data-list'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { StatusBadge } from '@/components/ui/status-badge'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { linkClass } from '@/components/ui/form-styles'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { useAuth } from '@/features/auth/use-auth'
import { AssignPlanDialog } from './plans/assign-plan-dialog'
import { usePlatformTenants } from './hooks'
import { platformPaths } from './paths'
import type { PlatformTenant } from './types'

const workspaceListConfig = {
  search: true,
  filters: { enrollmentEnabled: ['true', 'false'] },
  sort: { first: { name: 'asc', agentCount: 'asc', enrollmentEnabled: 'asc' }, default: { key: 'name', dir: 'asc' } },
} as const

export function WorkspacesTable({ planId, unassigned, assignable = false, paramPrefix, caption, searchLabel, emptyMessage }: {
  planId?: string
  unassigned?: boolean
  assignable?: boolean
  paramPrefix: string
  caption: string
  searchLabel: string
  emptyMessage: string
}) {
  useLanguage()
  const { user } = useAuth()
  const [assignTenant, setAssignTenant] = useState<PlatformTenant | null>(null)
  const canAssign = assignable && user?.role === 'PlatformAdmin'
  const state = useListState({ ...workspaceListConfig, paramPrefix })
  const enrollment = state.filters.enrollmentEnabled
  const query = usePlatformTenants({
    ...toServerQuery(state),
    ...(planId ? { planId } : {}),
    ...(unassigned ? { unassigned: true } : {}),
    ...(enrollment ? { enrollmentEnabled: enrollment === 'true' } : {}),
  })
  const data = query.data
  const columns: Column<PlatformTenant>[] = [
    { key: 'name', sortable: true, card: 'title', header: tx('Çalışma alanı'), wrap: true, render: (tenant) => <Link className={`${linkClass} inline-flex min-h-6 items-center font-semibold`} to={platformPaths.tenant(tenant.tenantId)}>{tenant.name}</Link> },
    { key: 'agentCount', sortable: true, header: tx('Bilgisayarlar'), render: (tenant) => tenant.agentCount },
    { key: 'enrollmentEnabled', sortable: true, card: 'status', header: tx('Kayıt durumu'), render: (tenant) => <StatusBadge variant={tenant.enrollmentEnabled ? 'success' : 'neutral'}>{tenant.enrollmentEnabled ? tx('Kayıt açık') : tx('Kayıt kapalı')}</StatusBadge> },
  ]
  const enrollmentFacet: DataTableFacet = {
    key: 'enrollmentEnabled', label: tx('Kayıt durumu'), value: enrollment,
    onChange: value => state.setFilter('enrollmentEnabled', value === 'all' ? '' : value),
    options: [
      { value: 'all', label: tx('Tümü') },
      { value: 'true', label: tx('Kayıt açık') },
      { value: 'false', label: tx('Kayıt kapalı') },
    ],
  }
  const emptyMessageShown = data && data.totalCount > 0
    ? pastLastPageMessage()
    : state.filtering ? tx('Aramaya uygun çalışma alanı bulunamadı.') : emptyMessage
  return <>
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={caption} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(tenant) => tenant.tenantId}
          toolbar={{
            search: { value: state.search, onChange: state.setSearch, label: searchLabel, placeholder: tx('Çalışma alanı adı') },
            facets: [enrollmentFacet],
            onClear: state.filtering ? state.clear : undefined,
          }}
          rowActions={canAssign ? (tenant) => <DropdownMenuItem onClick={() => setAssignTenant(tenant)}>{tx('Plan ata')}</DropdownMenuItem> : undefined}
          rowActionsLabel={(tenant) => tenant.name}
          isPending={query.isPending} isFetching={query.isFetching} error={query.error} onRetry={() => void query.refetch()}
          filtering={state.filtering}
          emptyMessage={emptyMessageShown} onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching, label: caption }} />}
    {assignTenant && <AssignPlanDialog tenantId={assignTenant.tenantId}
      replacing={assignTenant.planId && assignTenant.planName ? { planId: assignTenant.planId, planName: assignTenant.planName } : null}
      onClose={() => setAssignTenant(null)} />}
  </>
}
