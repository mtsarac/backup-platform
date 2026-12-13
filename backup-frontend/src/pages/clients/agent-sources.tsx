import { tx, useLanguage } from '@/lib/i18n'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { Section } from '@/components/ui/section'
import { Notice } from '@/components/ui/notice'
import { useFileBrowse } from '@/features/file-browsing/hooks'
import type { FileBrowseEntry } from '@/features/file-browsing/types'

export function AgentSources({ agentId }: { agentId: string }) {
  useLanguage()
  const roots = useFileBrowse(agentId, { roots: true }, Boolean(agentId))
  const columns: Column<FileBrowseEntry>[] = [
    { key: 'name', header: tx('Kaynak'), card: 'title', wrap: true, render: entry => entry.name },
    { key: 'reference', header: tx('Başvuru'), render: entry => <code className="text-sm">{entry.relativePath}</code> },
  ]
  return <Section title={tx('Dosya kaynakları')} description={tx('Bu bilgisayarda yedekleme için izin verilen kök klasörler.')} flush>
    <Notice tone="info">{tx('Kaynaklar yedekleme programı kurulurken tanımlanır; buradan değiştirilemez.')}</Notice>
    {roots.data?.status === 'failed'
      ? <Notice tone="warning">{tx('Kaynaklar listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')}</Notice>
      : <QueryState isPending={roots.isPending} error={roots.error} onRetry={() => void roots.refetch()}>
        <DataTable rows={roots.data?.status === 'completed' ? roots.data.entries ?? [] : []} columns={columns} keyExtractor={entry => entry.relativePath ?? ''}
          caption={tx('Dosya kaynakları')} emptyMessage={tx('Bu bilgisayarda tanımlı dosya kaynağı yok.')} />
      </QueryState>}
  </Section>
}
