import { tx, useLanguage } from '@/lib/i18n'
import { Card, cardClass } from '@/components/ui/card'
import { Disclosure } from '@/components/ui/disclosure'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import { ArrowDown, ArrowUp, ChevronsRight, ChevronsUpDown } from 'lucide-react'
import { EmptyState } from '@/components/ui/empty-state'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { cn } from '@/lib/utils'

export type CardRole = 'title' | 'status' | 'actions' | 'hidden'

export interface Column<T> {
  readonly key: string
  readonly header: ReactNode
  readonly render: (row: T) => ReactNode
  readonly wrap?: boolean
  readonly selfLabeled?: boolean
  readonly card?: CardRole
  readonly sortable?: boolean
  readonly numeric?: boolean
  readonly hideBelowWide?: boolean
}

export type SortDirection = 'asc' | 'desc'
export interface SortState { key: string; direction: SortDirection; first: Record<string, SortDirection>; onChange: (key: string, direction: SortDirection) => void }

interface DataListProps<T> {
  rows: readonly T[]
  columns: readonly Column<T>[]
  keyExtractor: (row: T) => string
  emptyMessage: string
  emptyIcon?: LucideIcon
  onClearFilters?: () => void
  className?: string
  caption?: string
  sort?: SortState
}

const KEY_FIELDS = 3

type ListProps<T> = Pick<DataListProps<T>, 'columns' | 'keyExtractor' | 'className' | 'caption' | 'sort'> & { rows: readonly T[] }

function Cards<T>({ rows, columns, keyExtractor, className, caption }: ListProps<T>) {
  useLanguage()
  const untagged = columns.filter(column => !column.card)
  const title = columns.find(column => column.card === 'title') ?? untagged[0]
  const visibleFields = untagged.filter(column => column !== title)
  const shown = visibleFields.length === KEY_FIELDS + 1 ? KEY_FIELDS + 1 : KEY_FIELDS
  const primaryFields = visibleFields.slice(0, shown)
  const secondaryFields = visibleFields.slice(shown)
  const statuses = columns.filter(column => column.card === 'status')
  const actions = columns.filter(column => column.card === 'actions')
  return (
    <ul aria-label={caption} className={cn('space-y-3', className)}>
      {rows.map((row) => (
        <Card as="li" key={keyExtractor(row)} className="space-y-3">
          <div className="flex flex-wrap items-start justify-between gap-2">
            {title && <h2 className="min-w-0 break-words text-base font-semibold text-foreground">{title.render(row)}</h2>}
            {statuses.length > 0 && <div className="flex flex-wrap items-center gap-2">{statuses.map(column => <span key={column.key}>{column.render(row)}</span>)}</div>}
          </div>
          {primaryFields.length > 0 && (
            <dl className="grid gap-x-6 gap-y-2 sm:grid-cols-2">
              {primaryFields.map((column) => (
                <div key={column.key} className="min-w-0">
                  <dt className={cn('text-sm text-muted-foreground', column.selfLabeled && 'sr-only')}>{column.header}</dt>
                  <dd className={cn('break-words text-body text-foreground', column.numeric && 'tabular-nums', !column.selfLabeled && 'mt-0.5')}>{column.render(row)}</dd>
                </div>
              ))}
            </dl>
          )}
          {secondaryFields.length > 0 && (
            <Disclosure title={tx('Diğer detaylar ({0})', { '0': String(secondaryFields.length) })}>
              <dl className="grid gap-x-6 gap-y-2 sm:grid-cols-2">
                {secondaryFields.map((column) => (
                  <div key={column.key} className="min-w-0">
                    <dt className={cn('text-sm text-muted-foreground', column.selfLabeled && 'sr-only')}>{column.header}</dt>
                    <dd className={cn('break-words text-body text-foreground', column.numeric && 'tabular-nums', !column.selfLabeled && 'mt-0.5')}>{column.render(row)}</dd>
                  </div>
                ))}
              </dl>
            </Disclosure>
          )}
          {actions.length > 0 && <div className="flex flex-wrap items-center gap-2">{actions.map(column => <span key={column.key}>{column.render(row)}</span>)}</div>}
        </Card>
      ))}
    </ul>
  )
}

function SortButton<T>({ column, sort }: { column: Column<T>; sort: SortState }) {
  const active = sort.key === column.key
  const Icon = !active ? ChevronsUpDown : sort.direction === 'asc' ? ArrowUp : ArrowDown
  const next = active ? (sort.direction === 'asc' ? 'desc' : 'asc') : sort.first[column.key] ?? 'asc'
  return <Button variant="ghost" size="sm" className="-ml-2.5 w-full min-w-control justify-start font-medium" onClick={() => sort.onChange(column.key, next)}>
    <span className="truncate">{column.header}</span><Icon aria-hidden="true" className={cn('size-3.5 shrink-0', !active && 'opacity-50')} />
  </Button>
}

export function SortMenu({ options, sort }: { options: readonly { key: string; label: string }[]; sort: SortState }) {
  const choices = options.flatMap(option => (['asc', 'desc'] as const).map(direction => ({ value: `${option.key}:${direction}`, label: direction === 'asc' ? tx('{0}, artan', { '0': option.label }) : tx('{0}, azalan', { '0': option.label }) })))
  return <Field label={tx('Sırala')}>{control =>
    <Select value={`${sort.key}:${sort.direction}`} onValueChange={value => { if (!value) return; const [key, direction] = value.split(':'); if (!key || !direction) return; sort.onChange(key, direction as SortDirection) }}>
      <SelectTrigger {...control}><SelectValue>{(value: string) => choices.find(choice => choice.value === value)?.label}</SelectValue></SelectTrigger>
      <SelectContent>{choices.map(choice => <SelectItem key={choice.value} value={choice.value}>{choice.label}</SelectItem>)}</SelectContent>
    </Select>}
  </Field>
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

function Rows<T>({ rows, columns, keyExtractor, className, caption, sort }: ListProps<T>) {
  useLanguage()
  const { box, overflowing, more } = useOverflow()
  const stuck = (column: Column<T>) => overflowing && column.card === 'actions' ? 'sticky right-0 border-l border-border' : undefined
  return (
    <div data-slot="data-table" className={cn(cardClass, 'overflow-hidden', className)}>
      {more && <p aria-hidden="true" className="flex items-center justify-end gap-1 border-b border-border bg-muted px-3 py-1.5 text-xs text-muted-foreground"><ChevronsRight className="size-3.5" />{tx('Diğer sütunlar için sağa kaydırın')}</p>}
      <div ref={box} tabIndex={overflowing ? 0 : undefined} role={overflowing ? 'region' : undefined} aria-label={overflowing ? caption ?? tx('Tablo') : undefined} className="overflow-x-auto focus-visible:outline-offset-[-3px]">
        <Table className="table-fixed border-collapse text-body">
          {caption && <caption className="sr-only">{caption}</caption>}
          <TableHeader>
            <TableRow className="border-b border-border bg-muted text-left text-sm text-muted-foreground">
              {columns.map((column) => <TableHead key={column.key} aria-sort={column.sortable && sort ? sort.key === column.key ? (sort.direction === 'asc' ? 'ascending' : 'descending') : 'none' : undefined} className={cn('overflow-hidden text-ellipsis bg-muted py-2 [&_button]:focus-visible:ring-inset', stuck(column))}>
                {column.sortable && sort ? <SortButton column={column} sort={sort} /> : column.header}
              </TableHead>)}
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.map((row) => (
              <TableRow key={keyExtractor(row)} className="group/row border-b border-border last:border-b-0 hover:bg-muted">
                {columns.map((column) => (
                  <TableCell key={column.key} className={cn('px-3 py-2 align-top text-foreground [&_a]:focus-visible:outline-offset-[-3px] [&_button]:min-h-control [&_button]:min-w-control [&_button]:py-1 [&_button]:text-sm [&_button]:focus-visible:ring-inset', column.numeric && 'text-right tabular-nums', column.card === 'actions' ? 'whitespace-nowrap [&_.flex-wrap]:flex-nowrap' : column.wrap ? '[overflow-wrap:anywhere]' : 'overflow-hidden text-ellipsis whitespace-nowrap', overflowing && column.card === 'actions' && 'bg-card group-hover/row:bg-muted', stuck(column))}>{column.render(row)}</TableCell>
                ))}
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </div>
  )
}

export function DataList<T>({ rows, columns, keyExtractor, emptyMessage, emptyIcon, onClearFilters, className, caption, sort }: DataListProps<T>) {
  useLanguage()
  const large = useLargeScreen()
  const List = large ? Rows<T> : Cards<T>
  return (
    <div className="space-y-4">
      {rows.length === 0
        ? <div className={cn(cardClass, className)}><EmptyState icon={emptyIcon} message={emptyMessage} onClearFilters={onClearFilters} /></div>
        : <>
          {!large && sort && <SortMenu options={columns.filter(column => column.sortable).map(column => ({ key: column.key, label: String(column.header) }))} sort={sort} />}
          <List rows={rows} columns={columns} keyExtractor={keyExtractor} className={className} caption={caption} sort={sort} />
        </>}
    </div>
  )
}
