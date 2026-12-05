import { DataList, type Column } from '@/components/data/data-list'
import { tx, useLanguage } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'
import type { DemoRequest } from './types'

export function DemoRequestsTable({ rows }: { rows: readonly DemoRequest[] }) {
  useLanguage()
  const columns: Column<DemoRequest>[] = [
    { key: 'name', card: 'title', header: tx('Ad'), wrap: true, render: (row) => <span className="font-medium">{row.name}</span> },
    { key: 'company', header: tx('Şirket'), wrap: true, render: (row) => row.company },
    { key: 'email', header: tx('E-posta'), wrap: true, render: (row) => <a className="underline underline-offset-2" href={`mailto:${row.email}`}>{row.email}</a> },
    { key: 'message', header: tx('Mesaj'), wrap: true, render: (row) => row.message },
    { key: 'createdAt', header: tx('Talep zamanı'), render: (row) => formatDateTime(row.createdAt) },
  ]
  return <DataList caption={tx('Demo talepleri')} rows={rows} columns={columns} keyExtractor={(row) => `${row.createdAt}|${row.email}`} emptyMessage={tx('Henüz demo talebi yok.')} />
}
