import { tx, useLanguage } from '@/lib/i18n'
import { Card, cardClass } from '@/components/ui/card'
import { Disclosure } from '@/components/ui/disclosure'
import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import { EmptyState } from '@/components/ui/empty-state'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { cn } from '@/lib/utils'
import { TableGrid } from './table-grid'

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
  readonly hiddenByDefault?: boolean
  readonly width?: string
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

export function SortMenu({ options, sort }: { options: readonly { key: string; label: string }[]; sort: SortState }) {
  const choices = options.flatMap(option => (['asc', 'desc'] as const).map(direction => ({ value: `${option.key}:${direction}`, label: direction === 'asc' ? tx('{0}, artan', { '0': option.label }) : tx('{0}, azalan', { '0': option.label }) })))
  return <Field label={tx('Sırala')}>{control =>
    <Select value={`${sort.key}:${sort.direction}`} onValueChange={value => { if (!value) return; const [key, direction] = value.split(':'); if (!key || !direction) return; sort.onChange(key, direction as SortDirection) }}>
      <SelectTrigger {...control}><SelectValue>{(value: string) => choices.find(choice => choice.value === value)?.label}</SelectValue></SelectTrigger>
      <SelectContent>{choices.map(choice => <SelectItem key={choice.value} value={choice.value}>{choice.label}</SelectItem>)}</SelectContent>
    </Select>}
  </Field>
}

export function DataList<T>({ rows, columns, keyExtractor, emptyMessage, emptyIcon, onClearFilters, className, caption, sort }: DataListProps<T>) {
  useLanguage()
  const large = useLargeScreen()
  return (
    <div className="space-y-4">
      {rows.length === 0
        ? <div className={cn(cardClass, className)}><EmptyState icon={emptyIcon} message={emptyMessage} onClearFilters={onClearFilters} /></div>
        : <>
          {!large && sort && <SortMenu options={columns.filter(column => column.sortable).map(column => ({ key: column.key, label: String(column.header) }))} sort={sort} />}
          {large ? <TableGrid rows={rows} columns={columns} keyExtractor={keyExtractor} className={className} caption={caption} sort={sort} /> : <Cards rows={rows} columns={columns} keyExtractor={keyExtractor} className={className} caption={caption} />}
        </>}
    </div>
  )
}
