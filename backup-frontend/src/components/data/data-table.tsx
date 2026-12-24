import { Fragment, useEffect, useMemo, useRef, useState, isValidElement, type ReactNode } from 'react'
import { getCoreRowModel, useReactTable, type ColumnDef } from '@tanstack/react-table'
import { ArrowDown, ArrowUp, ChevronDown, ChevronsUpDown, Columns3, EllipsisVertical } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { StableText } from '@/components/ui/stable-text'
import { Card } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { CheckField } from '@/components/ui/check-field'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { EmptyState } from '@/components/ui/empty-state'
import { ErrorNotice } from '@/components/ui/notice'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { SearchInput } from '@/components/ui/search-input'
import { Skeleton } from '@/components/ui/skeleton'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { TechnicalDetailsPanel } from '@/components/ui/technical-details-panel'
import { TooltipText } from '@/components/ui/tooltip-text'
import type { TechnicalItem } from '@/components/ui/technical-details'
import { useLargeScreen, useWideScreen } from '@/hooks/use-large-screen'
import { actionName } from '@/lib/accessible-name'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { DataList, type Column, type SortState } from './data-list'
import { Pagination } from './pagination'

export interface DataTableStaleData {
  lastDataAt?: string | null
  partial?: boolean
}

export interface DataTablePagination {
  page: number
  pageSize: number
  totalCount: number
  onPageChange: (page: number, options?: { replace?: boolean }) => void
  pageSizeOptions?: readonly number[]
  onPageSizeChange?: (size: number) => void
  disabled?: boolean
  label?: string
}

export interface DataTableSearch {
  value: string
  onChange: (value: string) => void
  label: string
  placeholder?: string
}

export interface DataTableFacetOption {
  value: string
  label: string
  count?: number
}

export interface DataTableFacet {
  key: string
  label: string
  value: string
  options: readonly DataTableFacetOption[]
  onChange: (value: string) => void
}

export interface DataTableToolbar {
  search?: DataTableSearch
  facets?: readonly DataTableFacet[]
  filter?: ReactNode
  extra?: ReactNode
  trailing?: ReactNode
  active?: boolean
  onClear?: () => void
}

export interface DataTableSelection<T> {
  selected: readonly string[]
  onChange: (ids: string[]) => void
  actions?: ReactNode
  selectable?: (row: T) => boolean
}

export type DataTableException =
  | 'activity-feed'
  | 'no-search-single-job'
  | 'few-rows-one-field'
  | 'no-useful-filter'

export type DataTableFullToolbar = DataTableToolbar & { search: DataTableSearch } & (
  | { facets: readonly DataTableFacet[]; filter?: ReactNode }
  | { filter: ReactNode; facets?: readonly DataTableFacet[] }
)

interface DataTableCoreProps<T> {
  rows: readonly T[]
  columns: readonly Column<T>[]
  keyExtractor: (row: T) => string
  caption: string
  isPending?: boolean
  isFetching?: boolean
  error?: unknown
  onRetry?: () => void
  emptyMessage: string
  noResultsMessage?: string
  filtering?: boolean
  emptyAction?: ReactNode
  onClearFilters?: () => void
  columnVisibility?: boolean
  selection?: DataTableSelection<T>
  rowActions?: (row: T) => ReactNode
  rowActionsLabel?: (row: T) => string
  details?: (row: T) => readonly TechnicalItem[] | undefined
  expansion?: DataTableExpansion<T>
  staleData?: DataTableStaleData
  className?: string
}

export type DataTableProps<T> = DataTableCoreProps<T> & (
  | { toolbar: DataTableFullToolbar | undefined; sort: SortState | undefined; pagination: DataTablePagination | undefined; exception?: DataTableException }
  | { exception: DataTableException; toolbar?: DataTableToolbar; sort?: SortState; pagination?: DataTablePagination }
)

export interface DataTableExpansion<T> {
  isExpanded: (row: T) => boolean
  render: (row: T) => ReactNode
}

const SKELETON_ROWS = 5
function plainText(node: ReactNode): string {
  if (typeof node === 'string' || typeof node === 'number') return String(node)
  if (Array.isArray(node)) return node.map(plainText).join('')
  if (isValidElement<{ children?: ReactNode }>(node)) return plainText(node.props.children)
  return ''
}

function SortHeader<T>({ column, sort }: { column: Column<T>; sort: SortState }) {
  const headerText = plainText(column.header)
  const active = sort.key === column.key
  const Icon = !active ? ChevronsUpDown : sort.direction === 'asc' ? ArrowUp : ArrowDown
  const next = active ? (sort.direction === 'asc' ? 'desc' : 'asc') : sort.first[column.key] ?? 'asc'
  return <Button type="button" variant="ghost" size="sm" className="-ml-2 w-full min-w-control justify-start" onClick={() => sort.onChange(column.key, next)}>
    {headerText ? <TooltipText text={headerText} className="min-w-0 flex-1" /> : column.header}<Icon aria-hidden="true" className={cn('size-3.5 shrink-0', !active && 'opacity-50')} />
  </Button>
}

function ariaSort<T>(column: Column<T>, sort?: SortState) {
  if (!column.sortable || !sort) return undefined
  if (sort.key !== column.key) return 'none'
  return sort.direction === 'asc' ? 'ascending' : 'descending'
}

function headClass<T>(column: Column<T>) {
  return cn('h-control', column.card === 'actions' && 'w-20 sticky right-0 bg-card text-right', column.width, column.key === '__select' && 'w-[calc(var(--control-target)+1.5rem)]', column.numeric && 'text-right')
}

function cellClass<T>(column: Column<T>) {
  if (column.card === 'actions') return 'h-control px-3 py-0 align-middle sticky right-0 bg-card whitespace-nowrap text-right'
  return cn('h-control overflow-hidden text-ellipsis px-3 py-1.5 align-middle [&_a]:relative [&_a]:-mx-1 [&_a]:px-1 [&_a]:min-h-0 [&_a]:after:absolute [&_a]:after:inset-x-0 [&_a]:after:-inset-y-2 [&_a]:after:content-[""]', column.numeric && 'text-right tabular-nums', column.wrap ? '[overflow-wrap:anywhere]' : 'whitespace-nowrap')
}

function Grid<T>({ rows, columns, keyExtractor, caption, sort, expansion }: Pick<DataTableProps<T>, 'rows' | 'columns' | 'keyExtractor' | 'caption' | 'sort'> & { expansion?: DataTableExpansion<T> }) {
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
    <Table aria-label={caption} className="table-fixed">
      <TableHeader>
        {table.getHeaderGroups().map(group => (
          <TableRow key={group.id} className="hover:bg-transparent">
            {group.headers.map(header => {
              const column = source(header.column.id)
              const headerText = plainText(column.header)
              return <TableHead key={header.id} aria-sort={ariaSort(column, sort)} className={headClass(column)}>
                {column.card === 'actions' ? <span className="sr-only">{column.header}</span> : column.sortable && sort ? <SortHeader column={column} sort={sort} /> : headerText ? <TooltipText text={headerText} className="w-full" /> : column.header}
              </TableHead>
            })}
          </TableRow>
        ))}
      </TableHeader>
      <TableBody>
        {table.getRowModel().rows.map(row => {
          const expanded = expansion?.isExpanded(row.original) ?? false
          return <Fragment key={row.id}>
            <TableRow className="h-control">
              {row.getVisibleCells().map(cell => {
                const column = source(cell.column.id)
                const content = column.render(row.original)
                const tooltip = !column.wrap && column.card !== 'actions' && (typeof content === 'string' || typeof content === 'number')
                return <TableCell key={cell.id} className={cellClass(column)}>{tooltip ? <TooltipText text={String(content)}>{content}</TooltipText> : content}</TableCell>
              })}
            </TableRow>
            {expanded && <TableRow className="hover:bg-transparent">
              <TableCell colSpan={row.getVisibleCells().length} className="bg-muted/40 p-3 align-top whitespace-normal">
                {expansion!.render(row.original)}
              </TableCell>
            </TableRow>}
          </Fragment>
        })}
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

function StaleDataLine({ lastDataAt, partial }: DataTableStaleData) {
  const time = lastDataAt ? formatDateTime(lastDataAt, tx('Bilinmiyor')) : null
  const text = partial
    ? time ? tx('Bazı sunucuların listesi güncel değil. En eski güncelleme: {0}', { '0': time }) : tx('Bazı sunucuların listesi güncel değil. Son güncelleme zamanı bilinmiyor.')
    : time ? tx('Liste güncel değil. Son güncelleme: {0}', { '0': time }) : tx('Liste güncel değil. Son güncelleme zamanı bilinmiyor.')
  return <p className="min-h-5 text-xs text-muted-foreground">{text}</p>
}

function FacetFilter({ facet }: { facet: DataTableFacet }) {
  const [open, setOpen] = useState(false)
  const active = facet.options.find(option => option.value === facet.value)
  return <Popover open={open} onOpenChange={setOpen}>
    <PopoverTrigger render={<Button type="button" variant="outline" size="sm" className={cn('min-w-40 justify-between', facet.value && 'border-dashed')} />}>
      <TooltipText text={`${facet.label}${facet.value && active ? `: ${active.label}` : ''}`} className="min-w-0 flex-1" />
      {active?.count !== undefined && <Badge tone="neutral" className="tabular-nums" aria-hidden="true">{active.count}</Badge>}
      <ChevronDown aria-hidden="true" className="size-3.5 shrink-0 text-muted-foreground" />
    </PopoverTrigger>
    <PopoverContent align="start" className="w-56 space-y-1">
      {facet.options.map(option => <Button key={option.value} type="button" variant={option.value === facet.value ? 'secondary' : 'ghost'} size="sm" className="w-full justify-between" aria-pressed={option.value === facet.value} onClick={() => { facet.onChange(option.value); setOpen(false) }}>
        <TooltipText text={option.label} className="min-w-0 flex-1" />
        {option.count !== undefined && <span className="tabular-nums text-muted-foreground" aria-hidden="true">{option.count}</span>}
      </Button>)}
    </PopoverContent>
  </Popover>
}

function ColumnChooser<T>({ columns, hidden, onToggle }: { columns: readonly Column<T>[]; hidden: Readonly<Record<string, boolean>>; onToggle: (key: string) => void }) {
  const hideable = columns.filter(column => column.card !== 'actions' && !column.key.startsWith('__'))
  if (hideable.length < 2) return null
  return <Popover>
    <PopoverTrigger render={<Button type="button" variant="outline" size="sm" className="w-28 justify-center" />}>
      <Columns3 aria-hidden="true" className="size-4 shrink-0" /><StableText text={tx('Sütunlar')} />
    </PopoverTrigger>
    <PopoverContent align="end" className="space-y-1">
      {hideable.map(column => <CheckField key={column.key} label={typeof column.header === 'string' ? column.header : column.key} checked={!hidden[column.key]} onChange={() => onToggle(column.key)} />)}
    </PopoverContent>
  </Popover>
}

function Toolbar<T>({ toolbar, columns, hidden, onToggle }: { toolbar: DataTableToolbar; columns: readonly Column<T>[]; hidden: Readonly<Record<string, boolean>>; onToggle: (key: string) => void }) {
  const active = toolbar.active || Boolean(toolbar.search?.value || toolbar.facets?.some(facet => facet.value))
  return <div className="flex flex-wrap items-center gap-2">
    {toolbar.search && <SearchInput className="w-full sm:w-56" value={toolbar.search.value} onCommit={toolbar.search.onChange} label={toolbar.search.label} placeholder={toolbar.search.placeholder} />}
    {toolbar.facets?.map(facet => <FacetFilter key={facet.key} facet={facet} />)}
    {toolbar.filter}
    {toolbar.extra}
    {active && toolbar.onClear && <Button type="button" variant="ghost" size="sm" onClick={toolbar.onClear}>{tx('Filtreleri temizle')}</Button>}
    <div className="ms-auto"><ColumnChooser columns={columns} hidden={hidden} onToggle={onToggle} /></div>
    {toolbar.trailing}
  </div>
}

export function DataTable<T>({ rows, columns, keyExtractor, caption, sort, isPending, isFetching, error, onRetry, emptyMessage, noResultsMessage, filtering, emptyAction, onClearFilters, toolbar, pagination, columnVisibility = true, selection, rowActions, rowActionsLabel, details, expansion, staleData, className }: DataTableProps<T>) {
  useLanguage()
  const large = useLargeScreen()
  const wide = useWideScreen()
  const [hidden, setHidden] = useState<Record<string, boolean>>({})
  const [detailsRow, setDetailsRow] = useState<T | null>(null)
  const totalIsCurrent = !isFetching && !error
  const pastEnd = pagination && totalIsCurrent && !pagination.disabled && pagination.totalCount > 0 ? Math.max(1, Math.ceil(pagination.totalCount / Math.max(1, pagination.pageSize))) : 0
  const clampTo = pagination && pastEnd > 0 && pagination.page > pastEnd ? pastEnd : null
  const onPageChange = pagination?.onPageChange
  useEffect(() => { if (clampTo !== null) onPageChange?.(clampTo, { replace: true }) }, [clampTo, onPageChange])
  const effectiveHidden = Object.fromEntries(columns.map(column => [column.key, hidden[column.key] ?? (columnVisibility && large && (column.hiddenByDefault === true || !wide && column.hideBelowWide === true))]))
  const toggleColumn = (key: string) => setHidden(current => ({ ...current, [key]: !effectiveHidden[key] }))
  const visible = columns.filter(column => !effectiveHidden[column.key])
  const selected = selection?.selected ?? []
  const selectedSet = new Set(selected)
  const pageIds = rows.filter(row => selection?.selectable?.(row) ?? true).map(keyExtractor)
  const allSelected = pageIds.length > 0 && pageIds.every(id => selectedSet.has(id))
  const toggleAll = () => selection?.onChange(allSelected ? selected.filter(id => !pageIds.includes(id)) : [...new Set([...selected, ...pageIds])])
  const toggleOne = (id: string) => selection?.onChange(selectedSet.has(id) ? selected.filter(item => item !== id) : [...selected, id])
  const actionColumn: Column<T> | null = rowActions || details ? {
    key: '__actions',
    header: tx('İşlemler'),
    card: 'actions',
    sortable: false,
    render: row => {
      const items = details?.(row)
      const menu = rowActions?.(row)
      if (!large) return items && items.length > 0 ? <Button type="button" variant="ghost" size="sm" onClick={() => setDetailsRow(row)}>{tx('Teknik ayrıntılar')}</Button> : null
      if (!menu && (!items || items.length === 0)) return null
      return <DropdownMenu>
        <DropdownMenuTrigger render={<Button type="button" size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), rowActionsLabel?.(row) ?? tx('Satır işlemleri'))} />}>
          <EllipsisVertical aria-hidden="true" className="size-4" />
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          {menu}
          {items && items.length > 0 && <DropdownMenuItem onClick={() => setDetailsRow(row)}>{tx('Teknik ayrıntılar')}</DropdownMenuItem>}
        </DropdownMenuContent>
      </DropdownMenu>
    },
  } : null
  const selectColumn: Column<T> | null = selection && large ? {
    key: '__select',
    header: <Checkbox aria-label={tx('Sayfadaki tüm satırları seç')} checked={allSelected} disabled={pageIds.length === 0} onCheckedChange={toggleAll} />,
    card: 'hidden',
    render: row => <Checkbox aria-label={tx('Satırı seç')} checked={selectedSet.has(keyExtractor(row))} disabled={!(selection.selectable?.(row) ?? true)} onCheckedChange={() => toggleOne(keyExtractor(row))} />,
  } : null
  const allColumns = [...(selectColumn ? [selectColumn] : []), ...visible, ...(actionColumn ? [actionColumn] : [])]
  const detailsItems = detailsRow ? details?.(detailsRow) ?? [] : []
  const noResults = Boolean(filtering) && rows.length === 0
  const body = rows.length === 0
    ? <Card padding="none" className={className}><EmptyState message={noResults ? noResultsMessage ?? tx('Filtrelere uygun kayıt bulunamadı.') : emptyMessage} action={noResults ? undefined : emptyAction} onClearFilters={onClearFilters} /></Card>
    : large
      ? <Card padding="none" className={cn('overflow-x-auto [scrollbar-gutter:stable]', className)}><div role="group" aria-label={caption} tabIndex={0} className="min-w-0 outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"><Grid rows={rows} columns={allColumns} keyExtractor={keyExtractor} caption={caption} sort={sort} expansion={expansion} /></div></Card>
      : <DataList rows={rows} columns={allColumns} keyExtractor={keyExtractor} emptyMessage={emptyMessage} caption={caption} sort={sort} className={className} />
  return (
    <div className="space-y-4">
      {large && (toolbar || columnVisibility) && <Toolbar toolbar={toolbar ? { ...toolbar, onClear: rows.length > 0 ? toolbar.onClear : undefined } : {}} columns={columns} hidden={effectiveHidden} onToggle={toggleColumn} />}
      {selection && selected.length > 0 && <Card as="div" tone="subtle" padding="none" role="region" aria-label={tx('Seçilenler')} className="flex flex-wrap items-center gap-3 px-3 py-2 text-sm">
        <span className="font-medium text-foreground">{tx('{0} seçildi', { '0': selected.length })}</span>
        {selection.actions}
        <Button type="button" variant="ghost" size="sm" onClick={() => selection.onChange([])}>{tx('Seçimi temizle')}</Button>
      </Card>}
      {isPending ? <Loading caption={caption} /> : error ? <ErrorNotice title={tx('Veriler alınamadı')} error={error} onRetry={onRetry} /> : <div aria-busy={isFetching || undefined} className="space-y-4">
        {isFetching && <p role="status" className="sr-only">{tx('Güncelleniyor…')}</p>}
        {staleData && rows.length > 0 && <StaleDataLine {...staleData} />}
        {body}
        {pagination && <Pagination {...pagination} page={clampTo ?? pagination.page} />}
      </div>}
      <TechnicalDetailsPanel open={detailsRow !== null} onOpenChange={open => { if (!open) setDetailsRow(null) }} items={detailsItems} />
    </div>
  )
}
