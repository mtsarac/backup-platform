import { Fragment, useEffect, useRef, useState, type ReactNode } from 'react'
import { ArrowDown, ArrowUp, ChevronsRight, ChevronsUpDown } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { cn } from '@/lib/utils'
import type { Column, SortState } from './column'

interface TableGridProps<T> {
  rows: readonly T[]
  columns: readonly Column<T>[]
  keyExtractor: (row: T) => string
  caption?: string
  sort?: SortState
  expansion?: { isExpanded: (row: T) => boolean; render: (row: T) => ReactNode }
  className?: string
  list?: boolean
}

function SortHeader<T>({ column, sort }: { column: Column<T>; sort: SortState }) {
  const active = sort.key === column.key
  const Icon = !active ? ChevronsUpDown : sort.direction === 'asc' ? ArrowUp : ArrowDown
  const next = active ? (sort.direction === 'asc' ? 'desc' : 'asc') : sort.first[column.key] ?? 'asc'
  return <Button type="button" variant="ghost" size="sm" className="-ml-2.75 w-full min-w-control justify-start text-left" onClick={() => sort.onChange(column.key, next)}>
    <span className="truncate">{column.header}</span><Icon aria-hidden="true" className={cn('size-3.5 shrink-0', !active && 'opacity-50')} />
  </Button>
}

function ariaSort<T>(column: Column<T>, sort?: SortState) {
  if (!column.sortable || !sort) return undefined
  if (sort.key !== column.key) return 'none'
  return sort.direction === 'asc' ? 'ascending' : 'descending'
}

function headClass<T>(column: Column<T>, list: boolean) {
  return cn('h-control', column.card === 'actions' && `w-20 sticky right-0 ${list ? 'bg-muted' : 'bg-card'} text-right`, column.width, column.key === '__select' && 'w-[calc(var(--control-target)+1.5rem)]', column.numeric && 'text-right')
}

function cellClass<T>(column: Column<T>) {
  if (column.card === 'actions') return 'h-control px-3 py-0 align-middle sticky right-0 bg-card whitespace-nowrap text-right'
  return cn('h-control overflow-hidden text-ellipsis px-3 py-1.5 align-middle [&_a]:relative [&_a]:-mx-1 [&_a]:px-1 [&_a]:min-h-0 [&_a]:after:absolute [&_a]:after:inset-x-0 [&_a]:after:-inset-y-2 [&_a]:after:content-[""]', column.numeric && 'text-right tabular-nums', column.wrap ? '[overflow-wrap:anywhere]' : 'whitespace-nowrap')
}

function useOverflow() {
  const box = useRef<HTMLDivElement>(null)
  const [state, setState] = useState({ overflowing: false, more: false })
  useEffect(() => {
    const element = box.current
    if (!element) return
    const measure = () => {
      const overflowing = element.scrollWidth > element.clientWidth + 1
      const more = overflowing && element.scrollLeft + element.clientWidth < element.scrollWidth - 1
      setState(previous => previous.overflowing === overflowing && previous.more === more ? previous : { overflowing, more })
    }
    measure()
    element.addEventListener('scroll', measure, { passive: true })
    const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(measure) : undefined
    observer?.observe(element)
    if (element.firstElementChild) observer?.observe(element.firstElementChild)
    return () => { element.removeEventListener('scroll', measure); observer?.disconnect() }
  }, [])
  return { box, ...state }
}

export function TableGrid<T>({ rows, columns, keyExtractor, caption, sort, expansion, className, list = false }: TableGridProps<T>) {
  useLanguage()
  const { box, more } = useOverflow()
  return <Card data-slot="data-table" padding="none" className={cn('overflow-hidden', className)}>
    {more && <p aria-hidden="true" className="flex items-center justify-end gap-1 border-b border-border bg-muted px-3 py-1.5 text-xs text-muted-foreground"><ChevronsRight className="size-3.5" />{tx('Diğer sütunlar için sağa kaydırın')}</p>}
    <div ref={box} role="group" aria-label={caption} tabIndex={0} className="min-w-0 overflow-x-auto [scrollbar-gutter:stable] outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring">
      <Table aria-label={caption} className="table-fixed">
        <TableHeader>
          <TableRow className={cn('hover:bg-transparent', list && 'border-b border-border bg-muted text-left text-sm text-muted-foreground')}>
            {columns.map(column => (
              <TableHead key={column.key} aria-sort={ariaSort(column, sort)} className={headClass(column, list)}>
                {column.card === 'actions' && !list ? <span className="sr-only">{column.header}</span> : column.sortable && sort ? <SortHeader column={column} sort={sort} /> : <span className="block truncate">{column.header}</span>}
              </TableHead>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map(row => {
            const expanded = expansion?.isExpanded(row) ?? false
            return <Fragment key={keyExtractor(row)}>
              <TableRow className="h-control">
                {columns.map(column => (
                  <TableCell key={column.key} className={cellClass(column)}>{column.render(row)}</TableCell>
                ))}
              </TableRow>
              {expanded && <TableRow className="hover:bg-transparent">
                <TableCell colSpan={columns.length} className="bg-muted/40 p-3 align-top whitespace-normal">{expansion?.render(row)}</TableCell>
              </TableRow>}
            </Fragment>
          })}
        </TableBody>
      </Table>
    </div>
  </Card>
}
