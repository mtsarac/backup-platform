import { foldSearch } from './fold-search'
import type { ListState, FilterSpec } from './use-list-state'

interface ClientListOptions<T, K extends string, F extends Record<string, FilterSpec>> {
  searchText?: (row: T) => string
  filters?: { [N in keyof F]?: (row: T, value: string) => boolean }
  comparators: Record<K, (a: T, b: T) => number>
  tieBreak?: (a: T, b: T) => number
  pageSize?: number
}

interface ListRowsOptions<T> {
  search: string
  searchText?: (row: T) => string
  matches?: (row: T) => boolean
  compare: (a: T, b: T) => number
  dir: 'asc' | 'desc'
  tieBreak?: (a: T, b: T) => number
  page: number
  pageSize?: number
}

export function listRows<T>(rows: readonly T[], { search, searchText, matches, compare, dir, tieBreak, page: wanted, pageSize }: ListRowsOptions<T>) {
  const needle = foldSearch(search.trim())
  const matching = rows.filter(row => (!needle || foldSearch(searchText?.(row) ?? '').includes(needle)) && (matches?.(row) ?? true))
  const sorted = matching.toSorted((a, b) => { const order = compare(a, b); return (dir === 'asc' || !Number.isFinite(order) ? order : -order) || (tieBreak?.(a, b) ?? 0) })
  const pageCount = pageSize ? Math.max(1, Math.ceil(sorted.length / pageSize)) : 1
  const page = Math.min(wanted, pageCount)
  return { rows: pageSize ? sorted.slice((page - 1) * pageSize, page * pageSize) : sorted, total: sorted.length, page, pageCount }
}

export function useClientList<T, K extends string, F extends Record<string, FilterSpec>>(rows: readonly T[], state: ListState<K, F>, options: ClientListOptions<T, K, F>) {
  const active = Object.entries(state.filters).filter(([, value]) => value) as [keyof F & string, string][]
  return listRows(rows, {
    search: state.search,
    searchText: options.searchText,
    matches: row => active.every(([name, value]) => options.filters?.[name]?.(row, value) ?? true),
    compare: options.comparators[state.sort.key],
    dir: state.sort.dir,
    tieBreak: options.tieBreak,
    page: state.page,
    pageSize: options.pageSize,
  })
}
