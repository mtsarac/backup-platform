import { DataTable, type DataTableException } from './data-table'
import type { Column } from './data-list'

interface Row { id: string }
const rows: Row[] = [{ id: '1' }]
const columns: Column<Row>[] = [{ key: 'id', header: 'Id', render: row => row.id }]
const base = { rows, columns, keyExtractor: (row: Row) => row.id, caption: 'Rows', emptyMessage: 'No rows.' }
const search = { value: '', onChange: () => undefined, label: 'Ara' }
const facet = { key: 'state', label: 'Durum', value: '', options: [{ value: '', label: 'Tümü' }], onChange: () => undefined }
const sort = { key: 'id', direction: 'asc' as const, first: { id: 'asc' as const }, onChange: () => undefined }
const pagination = { page: 1, pageSize: 10, totalCount: 1, onPageChange: () => undefined }

export function complete(): void {
  DataTable({ ...base, toolbar: { search, facets: [facet] }, sort, pagination })
}

export function withException(): void {
  DataTable({ ...base, exception: 'few-rows-one-field' satisfies DataTableException })
}

export function missingSearch(): void {
  // @ts-expect-error search is required
  DataTable({ ...base, toolbar: { facets: [facet] }, sort, pagination })
}

export function missingFilter(): void {
  // @ts-expect-error a filter is required
  DataTable({ ...base, toolbar: { search }, sort, pagination })
}

export function missingSort(): void {
  // @ts-expect-error sorting is required
  DataTable({ ...base, toolbar: { search, facets: [facet] }, pagination })
}

export function missingPagination(): void {
  // @ts-expect-error paging is required
  DataTable({ ...base, toolbar: { search, facets: [facet] }, sort })
}

export function missingEverything(): void {
  // @ts-expect-error an exception must be named
  DataTable(base)
}
