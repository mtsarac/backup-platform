import { useEffect, useMemo, useRef, type ReactNode } from 'react'
import { flexRender, getCoreRowModel, useReactTable, type ColumnDef } from '@tanstack/react-table'
import { ArrowDown, ArrowUp, ChevronsUpDown } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { EmptyState } from '@/components/ui/empty-state'
import { ErrorNotice } from '@/components/ui/notice'
import { Skeleton } from '@/components/ui/skeleton'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { cn } from '@/lib/utils'
import { DataList, type Column, type SortState } from './data-list'
import { Pagination } from './pagination'

export interface DataTablePagination {
  page: number
  pageSize: number
  totalCount: number
  onPageChange: (page: number, options?: { replace?: boolean }) => void
  disabled?: boolean
  label?: string
}

export interface DataTableProps<T> {
  rows: readonly T[]
  columns: readonly Column<T>[]
  keyExtractor: (row: T) => string
  caption: string
  sort?: SortState
  isPending?: boolean
  error?: unknown
  onRetry?: () => void
  emptyMessage: string
  emptyAction?: ReactNode
  onClearFilters?: () => void
  pagination?: DataTablePagination
  className?: string
}

const SKELETON_ROWS = 5

function SortHeader<T>({ column, sort }: { column: Column<T>; sort: SortState }) {
  const active = sort.key === column.key
  const Icon = !active ? ChevronsUpDown : sort.direction === 'asc' ? ArrowUp : ArrowDown
  const next = active ? (sort.direction === 'asc' ? 'desc' : 'asc') : sort.first[column.key] ?? 'asc'
  return <Button type="button" variant="ghost" size="sm" className="-ml-2" onClick={() => sort.onChange(column.key, next)}>
    {column.header}<Icon aria-hidden="true" className={cn('size-3.5', !active && 'opacity-50')} />
  </Button>
}

function ariaSort<T>(column: Column<T>, sort?: SortState) {
  if (!column.sortable || !sort) return undefined
  if (sort.key !== column.key) return 'none'
  return sort.direction === 'asc' ? 'ascending' : 'descending'
}

function headClass<T>(column: Column<T>) {
  return column.card === 'actions' ? 'sticky right-0 bg-card text-right' : undefined
}

function cellClass<T>(column: Column<T>) {
  if (column.card === 'actions') return 'sticky right-0 bg-card whitespace-nowrap text-right'
  return column.wrap ? 'min-w-40 max-w-80 [overflow-wrap:anywhere]' : 'whitespace-nowrap'
}

function Grid<T>({ rows, columns, keyExtractor, caption, sort }: Pick<DataTableProps<T>, 'rows' | 'columns' | 'keyExtractor' | 'caption' | 'sort'>) {
  const latest = useRef(columns)
  latest.current = columns
  const keys = columns.map(column => column.key).join()
  const defs = useMemo<ColumnDef<T>[]>(() => keys.split(',').map(key => ({
    id: key,
    cell: ({ row }) => latest.current.find(column => column.key === key)!.render(row.original),
  })), [keys])
  const table = useReactTable({
    data: rows as T[],
    columns: defs,
    getCoreRowModel: getCoreRowModel(),
    getRowId: keyExtractor,
    manualSorting: true,
    manualPagination: true,
  })
  const source = (id: string) => columns.find(column => column.key === id) as Column<T>
  return (
    <Table aria-label={caption}>
      <TableHeader>
        {table.getHeaderGroups().map(group => (
          <TableRow key={group.id} className="hover:bg-transparent">
            {group.headers.map(header => (
              <TableHead key={header.id} aria-sort={ariaSort(source(header.column.id), sort)} className={headClass(source(header.column.id))}>
                {source(header.column.id).sortable && sort ? <SortHeader column={source(header.column.id)} sort={sort} /> : source(header.column.id).header}
              </TableHead>
            ))}
          </TableRow>
        ))}
      </TableHeader>
      <TableBody>
        {table.getRowModel().rows.map(row => (
          <TableRow key={row.id}>
            {row.getVisibleCells().map(cell => (
              <TableCell key={cell.id} className={cellClass(source(cell.column.id))}>
                {flexRender(cell.column.columnDef.cell, cell.getContext())}
              </TableCell>
            ))}
          </TableRow>
        ))}
      </TableBody>
    </Table>
  )
}

function Loading({ caption }: { caption: string }) {
  return <Card role="status" aria-label={caption} className="space-y-3 p-5">
    {Array.from({ length: SKELETON_ROWS }, (_, index) => <Skeleton key={index} className="h-6 w-full" />)}
    <span className="sr-only">{tx('Yükleniyor…')}</span>
  </Card>
}

export function DataTable<T>({ rows, columns, keyExtractor, caption, sort, isPending, error, onRetry, emptyMessage, emptyAction, onClearFilters, pagination, className }: DataTableProps<T>) {
  useLanguage()
  const large = useLargeScreen()
  const pastEnd = pagination && !pagination.disabled && pagination.totalCount > 0 ? Math.max(1, Math.ceil(pagination.totalCount / Math.max(1, pagination.pageSize))) : 0
  const clampTo = pagination && pastEnd > 0 && pagination.page > pastEnd ? pastEnd : null
  const onPageChange = pagination?.onPageChange
  useEffect(() => { if (clampTo !== null) onPageChange?.(clampTo, { replace: true }) }, [clampTo, onPageChange])
  if (isPending) return <Loading caption={caption} />
  if (error) return <ErrorNotice title={tx('Veriler alınamadı')} error={error} onRetry={onRetry} />
  const body = rows.length === 0
    ? <Card padding="none" className={className}><EmptyState message={emptyMessage} action={emptyAction} onClearFilters={onClearFilters} /></Card>
    : large
      ? <Card padding="none" className={cn('overflow-x-auto', className)}><Grid rows={rows} columns={columns} keyExtractor={keyExtractor} caption={caption} sort={sort} /></Card>
      : <DataList rows={rows} columns={columns} keyExtractor={keyExtractor} emptyMessage={emptyMessage} caption={caption} sort={sort} className={className} />
  return (
    <div className="space-y-4">
      {body}
      {pagination && <Pagination {...pagination} page={clampTo ?? pagination.page} />}
    </div>
  )
}
