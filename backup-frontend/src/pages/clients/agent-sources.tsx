import { tx, useLanguage } from '@/lib/i18n'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { Section } from '@/components/ui/section'
import { Notice } from '@/components/ui/notice'
import { useFileBrowse } from '@/features/file-browsing/hooks'
import type { FileBrowseEntry } from '@/features/file-browsing/types'
import { useClientTable } from '@/features/lists/use-client-table'

export function AgentSources({ agentId }: { agentId: string }) {
  useLanguage()
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const rows = roots.data?.status === 'completed' ? roots.data.entries ?? [] : []
  const table = useClientTable<FileBrowseEntry, 'name' | 'reference'>({
    rows,
    searchText: entry => `${entry.name} ${entry.relativePath ?? ''}`,
    sortValue: (entry, key) => key === 'name' ? entry.name ?? null : entry.relativePath ?? null,
    first: { name: 'asc', reference: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<FileBrowseEntry>[] = [
    { key: 'name', header: tx('Kaynak'), card: 'title', wrap: true, sortable: true, render: entry => entry.name },
    { key: 'reference', header: tx('Başvuru'), sortable: true, render: entry => <code className="text-sm">{entry.relativePath}</code> },
  ]
  return <Section card title={tx('Dosya kaynakları')} description={tx('Bu bilgisayarda yedekleme için izin verilen kök klasörler.')} flush>
    <Notice tone="info">{tx('Kaynaklar yedekleme programı kurulurken tanımlanır; buradan değiştirilemez.')}</Notice>
    {roots.data?.status === 'failed'
      ? <Notice tone="warning">{tx('Kaynaklar listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>
      : <QueryState isPending={roots.isPending} error={roots.error} onRetry={() => void roots.refetch()}>
        <DataTable exception="few-rows-one-field" rows={table.items} columns={columns} keyExtractor={entry => entry.relativePath ?? ''}
          sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'reference', dir) }}
          toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Kaynak ara'), placeholder: tx('Kaynak veya başvuru') }, onClear: () => table.setSearch('') }}
          pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
          caption={tx('Dosya kaynakları')} emptyMessage={tx('Bu bilgisayarda tanımlı dosya kaynağı yok.')} />
      </QueryState>}
  </Section>
}
