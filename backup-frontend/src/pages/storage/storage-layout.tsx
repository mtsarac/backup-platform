import { tx, useLanguage } from '@/lib/i18n'
import { Link, Outlet } from 'react-router-dom'
import { Plus } from 'lucide-react'
import { buttonVariants } from '@/components/ui/button-variants'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { QueryState } from '@/components/data/query-state'
import { ErrorNotice } from '@/components/ui/notice'
import { linkClass } from '@/components/ui/form-styles'
import { toServerQuery } from '@/features/lists/server-list-query'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useTenantConnections } from '@/features/storage-connections/hooks'
import { useTenantStorageQuota } from '@/features/storage/hooks'
import { QuotaMeter } from '@/features/storage/quota-meter'
import { useArtifacts } from '@/features/artifacts/hooks'
import { formatBytes, formatDateTime } from '@/lib/format'
import type { BackupArtifact } from '@/features/artifacts/types'

const failedListConfig = {
  search: true,
  sort: { first: { createdAt: 'desc', size: 'desc', jobName: 'asc', databaseName: 'asc' }, default: { key: 'createdAt', dir: 'desc' } },
  pageKey: 'failed-page',
  paramPrefix: 'failed-',
} as const

const failedColumns = (base: string): Column<BackupArtifact>[] => [
  { key: 'jobName', header: tx('İş'), sortable: true, card: 'title', wrap: true, render: artifact => {
    const name = artifact.jobName || artifact.databaseName
    return artifact.runId ? <Link className={linkClass} to={`${base}/backup-runs/${artifact.runId}`}>{name || tx('Yedekleme denemesi')}</Link> : name || tx('Yedek dosyası')
  } },
  { key: 'databaseName', header: tx('Veritabanı'), sortable: true, wrap: true, render: artifact => artifact.databaseName || '-' },
  { key: 'size', header: tx('Boyut'), sortable: true, render: artifact => formatBytes(artifact.sizeBytes) },
  { key: 'createdAt', header: tx('Oluşturulma'), sortable: true, render: artifact => formatDateTime(artifact.createdAt) },
]

export function StorageLayout() {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const base = `/tenants/${tenantId}`
  const connections = useTenantConnections()
  const quota = useTenantStorageQuota()
  const failedState = useListState(failedListConfig)
  const failed = useArtifacts(tenantId, { ...toServerQuery(failedState), state: 'DeleteFailed' })
  const failures = [connections, quota, failed].filter(query => query.isError)
  return <div className="space-y-6">
    <PageHeader title={tx('Depolama')} actions={large && connections.data?.items.length ? <Link to={`${base}/storage/connections/new`} className={buttonVariants()}><Plus aria-hidden="true" className="size-4" />{tx('Depolama bağlantısı ekle')}</Link> : undefined} />
    {failures.length > 0 && <ErrorNotice title={tx('Depolama bilgileri alınamadı')} error={failures[0]!.error} onRetry={() => { failures.forEach(query => void query.refetch()) }} />}
    {failures.length === 0 && <>
      <QueryState isPending={quota.isPending} error={null}>
        {quota.data && <Section card title={tx('Depolama kullanımı')}>
          <p>{tx('Toplam boyut')}: {formatBytes(quota.data.usedBytes)}{quota.data.limitBytes !== null && <> · {tx('Kota')}: {formatBytes(quota.data.limitBytes)}</>}</p>
          {quota.data.limitBytes !== null && <QuotaMeter usedBytes={quota.data.usedBytes} reservedBytes={quota.data.reservedBytes} limitBytes={quota.data.limitBytes} state={quota.data.state} />}
        </Section>}
      </QueryState>
      <Outlet />
    </>}
    {failures.length === 0 && failed.data && (failed.data.totalCount > 0 || failedState.filtering) && <Section card flush title={tx('Silinemeyen yedek dosyaları')}>
      <div className="space-y-4">
        <DataTable exception="backend-search-only" caption={tx('Silinemeyen yedek dosyaları')} rows={failed.data.items} columns={failedColumns(base)} keyExtractor={artifact => artifact.id} sort={sortProps(failedState)}
          toolbar={{ search: { value: failedState.search, onChange: failedState.setSearch, label: tx('Yedek dosyası ara'), placeholder: tx('İş, veritabanı veya dosya adı') }, onClear: failedState.clear }}
          filtering={failedState.filtering}
          noResultsMessage={tx('Aramanızla eşleşen yedek dosyası yok.')}
          emptyMessage={failed.data.totalCount > 0 ? pastLastPageMessage() : tx('Aramanızla eşleşen yedek dosyası yok.')} onClearFilters={failedState.filtering ? failedState.clear : undefined}
          pagination={{ page: failedState.page, pageSize: failedState.pageSize, totalCount: failed.data.totalCount, onPageChange: failedState.setPage, disabled: failed.isFetching, label: tx('Silinemeyen yedek dosyası sayfaları') }} />
      </div>
    </Section>}
  </div>
}
