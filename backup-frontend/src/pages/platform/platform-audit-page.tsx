import { tx, useLanguage } from '@/lib/i18n'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { PageHeader } from '@/components/ui/page-header'
import { AccessDenied } from '@/components/auth/access-denied'
import { AuditTable } from '@/features/platform/audit-table'
import { platformCrumb } from '@/features/platform/crumbs'
import { usePlatformAudit } from '@/features/platform/hooks'
import { TenantPicker } from '@/features/platform/tenant-picker'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

const listConfig = {
  search: true,
  filters: { tenantId: 'text' },
  sort: { first: { at: 'desc', action: 'asc', actor: 'asc', tenant: 'asc' }, default: { key: 'at', dir: 'desc' } },
} as const

export function PlatformAuditPage() {
  useLanguage()
  const state = useListState(listConfig)
  const query = usePlatformAudit(toServerQuery(state))
  const data = query.data
  const empty = data?.totalCount === 0 && !state.filtering
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Ara'), placeholder: tx('İşlem, kullanıcı, hedef veya çalışma alanı') },
    extra: <TenantPicker value={state.filters.tenantId} onChange={(value) => state.setFilter('tenantId', value)} />,
    active: state.filtering,
    onClear: state.filtering ? state.clear : undefined,
  }
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx("Denetim kaydı")} description={tx("Kim, ne zaman, hangi çalışma alanında ne yaptı. Ham kodlar ve ayrıntı çiftleri “Teknik ayrıntılar” altındadır.")} />
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <AuditTable rows={data?.items ?? []} sort={sortProps(state)} toolbar={!empty ? toolbar : undefined} isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()} onClearFilters={state.filtering ? state.clear : undefined}
          emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Aramayla eşleşen kayıt yok.') : tx('Henüz audit kaydı yok.')}
          pagination={data ? { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching } : undefined} />}
  </div>
}
