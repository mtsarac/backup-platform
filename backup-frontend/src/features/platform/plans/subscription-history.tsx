import { AccessDenied } from '@/components/auth/access-denied'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { useSubscriptionHistory } from './hooks'
import { formatExactBytes, formatGb } from './storage'
import { assignedByLabel, overrideLabel, sourceLabel } from './subscription-labels'
import type { Subscription } from './types'

const listConfig = {
  search: true,
  filters: { status: ['Active', 'Suspended', 'Expired', 'Superseded'] },
  sort: { first: { startsAt: 'desc', plan: 'asc', status: 'asc' }, default: { key: 'startsAt', dir: 'desc' } },
  pageSize: 10,
  pageKey: 'subscription-page',
  paramPrefix: 'subscription-',
} as const

export function SubscriptionHistory({ tenantId }: { tenantId: string }) {
  useLanguage()
  const state = useListState(listConfig)
  const query = useSubscriptionHistory(tenantId, toServerQuery(state), true)
  const data = query.data
  const unknown = tx('Henüz bildirilmedi')
  const columns: Column<Subscription>[] = [
    { key: 'plan', sortable: true, card: 'title', header: tx('Plan'), wrap: true, render: (row) => <span className="font-medium">{row.planName}</span> },
    { key: 'status', sortable: true, card: 'status', header: tx('Durum'), render: (row) => <StatusBadge domain="subscription" status={row.status} /> },
    { key: 'startsAt', sortable: true, header: tx('Başlangıç'), render: (row) => formatDateTime(row.startsAt, unknown) },
    { key: 'endsAt', header: tx('Bitiş'), render: (row) => row.endsAt ? formatDateTime(row.endsAt, unknown) : tx('Süresiz') },
  ]
  return <Section title={tx("Abonelik geçmişi")} description={tx("Değiştirilen ve süresi dolan abonelikler korunur.")}>
    <div className="space-y-3">
      {isForbidden(query.error)
        ? <AccessDenied what={platformOnlyMessage()} />
        : <DataTable
            toolbar={{ search: { value: state.search, onChange: state.setSearch, label: tx("Plan ara"), placeholder: tx("Plan adı") }, facets: [{ key: 'status', label: tx('Durum'), value: state.filters.status, options: [{ value: '', label: tx('Tüm durumlar') }, { value: 'Active', label: tx('Etkin') }, { value: 'Suspended', label: tx('Askıda') }, { value: 'Expired', label: tx('Süresi doldu') }, { value: 'Superseded', label: tx('Değiştirildi') }], onChange: (value: string) => state.setFilter('status', value) }], onClear: state.clear }}
            details={row => {
              const limit = row.effectiveStorageLimit
              return [
                { label: tx("Etkin limit"), value: formatGb(limit.unlimited ? null : limit.bytes) },
                ...(!limit.unlimited && limit.bytes !== null ? [{ label: tx("Etkin limit (bayt)"), value: formatExactBytes(limit.bytes) }] : []),
                { label: tx("Limit kaynağı"), value: sourceLabel(limit.source) },
                { label: tx("Override"), value: overrideLabel(row.storageLimitOverride) },
                { label: tx("Atayan"), value: assignedByLabel(row) },
                { label: tx("Abonelik kimliği"), value: row.subscriptionId },
              ]
            }}
            caption={tx("Abonelik geçmişi")}
            rows={data?.items ?? []}
            columns={columns}
            keyExtractor={(row) => row.subscriptionId}
            sort={sortProps(state)}
            isPending={query.isPending}
            error={query.error}
            onRetry={() => void query.refetch()}
            emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx("Filtrelere uygun kayıt bulunamadı.") : tx("Abonelik geçmişi yok.")}
            onClearFilters={state.filtering ? state.clear : undefined}
            pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching, label: tx("Abonelik geçmişi sayfaları") }}
          />}
    </div>
  </Section>
}
