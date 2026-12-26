import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Link } from 'react-router-dom'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { StatusBadge } from '@/components/ui/status-badge'
import { useTenant } from '@/features/tenancy/use-tenant'
import { linkClass } from '@/components/ui/form-styles'
import { databaseAvailability, databaseSelectable, isStaleList } from './status'
import type { DiscoveryDatabase, DiscoveryInstanceDetail } from './types'
import { compareText } from '@/features/lists/compare'
import { listRows } from '@/features/lists/use-client-list'

const PAGE_SIZE = 10
const availabilityOrder = { available: 0, covered: 1, unavailable: 2 } as const

export function DatabaseTable({ instance, selected = [], onChange, onCredentialsNeeded }: { instance: DiscoveryInstanceDetail; selected?: readonly string[]; onChange?: (names: string[]) => void; onCredentialsNeeded?: (databaseName: string) => void }) {
  useLanguage()
  const { tenantId } = useTenant()
  const [search, setSearch] = useState('')
  const [availability, setAvailability] = useState('')
  const [sort, setSort] = useState<{ key: string; direction: 'asc' | 'desc' }>({ key: 'name', direction: 'asc' })
  const [page, setPage] = useState(1)
  const toggle = (name: string, checked: boolean) => onChange?.(checked ? [...selected, name] : selected.filter(item => item !== name))
  const stale = isStaleList(instance)
  const kind = (db: DiscoveryDatabase) => databaseAvailability(db, instance).kind
  const columns: Column<DiscoveryDatabase>[] = [
    { key: 'name', card: 'title', header: tx('Veritabanı'), wrap: true, sortable: true, render: db => {
      const reason = databaseAvailability(db, instance).reason
      const name = stale && onCredentialsNeeded
        ? <Button type="button" variant="link" size="sm" className="h-auto min-w-control p-0" onClick={() => onCredentialsNeeded(db.name)}>{db.name}</Button>
        : onChange ? <CheckField label={db.name} aria-label={tx("{0} seç", { "0": db.name })} checked={selected.includes(db.name)} disabled={!databaseSelectable(db, instance)} onChange={event => toggle(db.name, event.target.checked)} /> : db.name
      return <div className="space-y-0.5"><div>{name}</div>{reason && <p className="text-xs text-muted-foreground">{reason}</p>}</div>
    } },
    { key: 'backup', card: 'status', header: tx('Durum'), sortable: true, render: db => {
      const { kind } = databaseAvailability(db, instance)
      if (kind === 'available') return <StatusBadge level="safe">{tx("Yedeklenebilir")}</StatusBadge>
      if (kind === 'covered') return <StatusBadge level="info">{tx("Zaten yedekleniyor")}</StatusBadge>
      return <StatusBadge level={db.isSystem ? 'neutral' : 'attention'}>{tx("Yedeklenemez")}</StatusBadge>
    } },
    { key: 'jobs', header: tx('Yedekleme işi'), wrap: true, sortable: true, render: db => db.jobs.length === 0 ? <span className="text-muted-foreground">-</span> : <ul className="space-y-0.5">{db.jobs.map(job => <li key={job.id}><Link className={linkClass} to={`/tenants/${tenantId}/backup-jobs/${encodeURIComponent(job.id)}`}>{job.name}</Link></li>)}</ul> },
  ]
  const shown = stale ? columns.filter(column => column.key !== 'backup') : columns
  const text = (db: DiscoveryDatabase) => `${db.name} ${databaseAvailability(db, instance).reason ?? ''} ${db.jobs.map(job => job.name).join(' ')}`
  const compare = (a: DiscoveryDatabase, b: DiscoveryDatabase) => sort.key === 'name' ? compareText(a.name, b.name) : sort.key === 'backup' ? availabilityOrder[kind(a)] - availabilityOrder[kind(b)] : a.jobs.length - b.jobs.length
  const listed = listRows(instance.databases, {
    search,
    searchText: text,
    matches: db => !availability || kind(db) === availability,
    compare,
    dir: sort.direction,
    tieBreak: (a, b) => compareText(a.name, b.name),
    page,
    pageSize: PAGE_SIZE,
  })
  const clear = () => { setSearch(''); setAvailability(''); setPage(1) }
  const filtering = Boolean(search.trim() || availability)
  return <DataTable rows={listed.rows} columns={shown} keyExtractor={db => db.name} caption={tx("Veritabanları")} emptyMessage={tx("Bu sunucuda listelenmiş veritabanı yok.")}
    filtering={filtering} noResultsMessage={tx("Filtrelere uygun veritabanı bulunamadı.")} onClearFilters={filtering ? clear : undefined}
    staleData={stale ? { lastDataAt: instance.databasesCheckedAt } : undefined}
    sort={{ key: sort.key, direction: sort.direction, first: { name: 'asc', backup: 'asc', jobs: 'desc' }, onChange: (key, direction) => { setSort({ key, direction }); setPage(1) } }}
    toolbar={{
      search: { value: search, onChange: value => { setSearch(value); setPage(1) }, label: tx('Veritabanı ara'), placeholder: tx('Ad, neden veya iş') },
      facets: [{ key: 'availability', label: tx('Durum'), value: availability, options: [{ value: '', label: tx('Tümü') }, { value: 'available', label: tx('Yedeklenebilir') }, { value: 'covered', label: tx('Zaten yedekleniyor') }, { value: 'unavailable', label: tx('Yedeklenemez') }], onChange: value => { setAvailability(value); setPage(1) } }],
      onClear: clear,
    }}
    pagination={{ page: listed.page, pageSize: PAGE_SIZE, totalCount: listed.total, onPageChange: setPage, label: tx('Veritabanları sayfaları') }} />
}
